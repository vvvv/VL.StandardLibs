using NUnit.Framework;
using Stride.Core.Mathematics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using VL.Stride.Rendering;
using VL.Stride.Rendering.Materials;
using VL.Stride.Shaders.ShaderFX;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// What Stride does with the sources and parameter collections of nodes inside a material. <c>ShaderGraph.ResolveCompositionPaths</c> finds the sources of the
/// nodes by reference in the tree of the effect and subscribes their pins to the collection they were generated for, so it relies on all of it.
/// </summary>
[TestFixture, Category("StrideFacts")]
public class MaterialFactsTests : StrideTestFixture
{
    record Case(Material Material, IShaderFXInstance[] Instances);

    static Case Extension(string shader, Action<VLMaterialEmissiveFeature, IComputeNode> assign)
    {
        var node = new ShaderFXExtensionInstance(shader);
        var emissive = new VLMaterialEmissiveFeature();
        assign(emissive, node.Output);
        return new(MaterialHarness.CreateMaterial(MaterialHarness.NewDescriptor(emissive)), [node]);
    }

    /// <summary>The cases by name, built when a test asks for them.</summary>
    static readonly Dictionary<string, Func<Case>> Cases = new()
    {
        ["MaterialExtension"] = () => Extension("ShaderFXExtension_PerMaterial_ShaderFX", (e, n) => e.MaterialExtension = n),
        ["MaterialExtension with composition"] = () =>
        {
            var node = new ShaderFXExtensionInstance("ShaderFXExtensionCompose_PerMaterial_ShaderFX");
            var input = new ShaderFXInstance<Vector4>("ShaderFXFloat4_PerMaterial_ShaderFX");
            node.Set("Left", input.Output);
            var emissive = new VLMaterialEmissiveFeature { MaterialExtension = node.Output };
            return new(MaterialHarness.CreateMaterial(MaterialHarness.NewDescriptor(emissive)), [node, input]);
        },
        ["PixelAddition"] = () => Extension("ShaderFXPixelAddition_PerMaterial_ShaderFX", (e, n) => e.PixelAddition = n),
        ["VertexAddition"] = () => Extension("ShaderFXVertexAddition_PerMaterial_ShaderFX", (e, n) => e.VertexAddition = n),
        ["Diffuse and emissive color"] = () =>
        {
            var a = new ShaderFXInstance<Color4>("ShaderFXColorWithInt_PerMaterial_ShaderFX");
            var b = new ShaderFXInstance<Color4>("ShaderFXColorWithInt_PerMaterial_ShaderFX");
            var descriptor = MaterialHarness.NewDescriptor(diffuse: MaterialHarness.ToComputeColor(a.Output));
            descriptor.Attributes.Emissive = new MaterialEmissiveMapFeature(MaterialHarness.ToComputeColor(b.Output));
            return new(MaterialHarness.CreateMaterial(descriptor), [a, b]);
        },
        ["Material layer"] = () =>
        {
            var a = new ShaderFXInstance<Color4>("ShaderFXColorWithInt_PerMaterial_ShaderFX");
            var b = new ShaderFXInstance<Color4>("ShaderFXColorWithInt_PerMaterial_ShaderFX");
            var layer = MaterialHarness.CreateMaterial(MaterialHarness.NewDescriptor(diffuse: MaterialHarness.ToComputeColor(b.Output)));
            var descriptor = MaterialHarness.NewDescriptor(diffuse: MaterialHarness.ToComputeColor(a.Output));
            descriptor.Layers.Add(new MaterialBlendLayer { Material = layer, BlendMap = new ComputeFloat(0.5f) });
            return new(MaterialHarness.CreateMaterial(descriptor), [a, b]);
        },
        ["TessellationExtension"] = () =>
        {
            var node = new ShaderFXExtensionInstance("ShaderFXTessellation_PerMaterial_ShaderFX");
            var descriptor = MaterialHarness.NewDescriptor();
            descriptor.Attributes.Tessellation = new VLMaterialTessellationFeature
            {
                MaterialTessellationFeature = new MaterialTessellationFlatFeature(),
                MaterialExtension = node.Output,
                MaterialTessellationStream = "MaterialStream",
            };
            return new(MaterialHarness.CreateMaterial(descriptor), [node]);
        },
        ["CustomTessellation"] = () =>
        {
            var node = new ShaderFXExtensionInstance("ShaderFXTessellation_PerMaterial_ShaderFX");
            var descriptor = MaterialHarness.NewDescriptor();
            descriptor.Attributes.Tessellation = new MaterialCustomTessellationFeature { TessellationShader = node.Output, TessellationStream = "MaterialStream" };
            return new(MaterialHarness.CreateMaterial(descriptor), [node]);
        },
    };

    public static IEnumerable<string> CaseNames => Cases.Keys;

    /// <summary>
    /// The source a node returned is the very object found in the trees of the parameters of the pass: Stride neither clones the sources of the layers nor
    /// the ones added to the stages. The node generated once, with the parameter collection of the pass.
    /// If Stride starts cloning them, the registry (which finds sources by reference) no longer finds the nodes and their pins stay without subscription.
    /// </summary>
    [TestCaseSource(nameof(CaseNames))]
    public void Stride_TheSourceOfTheNodeIsInThePassByReference_AndItGeneratedWithTheParametersOfThePass(string name)
    {
        var c = Cases[name]();
        var pass = c.Material.Passes[0];
        Assert.That(c.Material.Passes, Has.Count.EqualTo(1));
        foreach (var instance in c.Instances)
        {
            var paths = MaterialHarness.FindPaths(pass, instance.ShaderClass!);
            // The pins of the compositions of a node also hold the source under the key of the pin (GenerateAndSetShaderSource), that is no place in the tree of the effect
            Assert.That(paths.Where(p => !p.StartsWith("Left:")).ToList(), Has.Count.EqualTo(1), $"{instance.ShaderName} found by reference: {string.Join(" | ", paths)}");
            Assert.That(instance.ParameterCollections[^1], Is.SameAs(pass.Parameters), "the last generation was for the pass");
            Assert.That(instance.ParameterCollections.Count(p => ReferenceEquals(p, pass.Parameters)), Is.EqualTo(1));
        }
    }

    /// <summary>
    /// A node in the layer material is generated when the layer material is created (with the parameters of its pass) and again when the outer material
    /// generates the layer (with the parameters of the outer pass). Both generations create a source, only the last one is in the effect of the outer material.
    /// If Stride reused the first generation, the pins would be subscribed to the collection of the layer only and the outer material would never get their values.
    /// </summary>
    [Test]
    public void Stride_ANodeInAMaterialLayerGeneratesInTheLayerMaterialAndInTheOuterMaterial()
    {
        var a = new ShaderFXInstance<Color4>("ShaderFXColorWithInt_PerMaterial_ShaderFX");
        var layer = MaterialHarness.CreateMaterial(MaterialHarness.NewDescriptor(diffuse: MaterialHarness.ToComputeColor(a.Output)));
        var layerSource = a.ShaderClass;
        var descriptor = MaterialHarness.NewDescriptor();
        descriptor.Layers.Add(new MaterialBlendLayer { Material = layer, BlendMap = new ComputeFloat(0.5f) });
        var material = MaterialHarness.CreateMaterial(descriptor);

        Assert.That(a.ParameterCollections, Has.Count.EqualTo(2));
        Assert.That(a.ParameterCollections[0], Is.SameAs(layer.Passes[0].Parameters));
        Assert.That(a.ParameterCollections[1], Is.SameAs(material.Passes[0].Parameters));
        Assert.That(a.ShaderClass, Is.Not.SameAs(layerSource), "a new source per generation");
        Assert.That(MaterialHarness.FindPaths(layer.Passes[0], layerSource!), Has.Count.EqualTo(1));
        Assert.That(MaterialHarness.FindPaths(material.Passes[0], layerSource!), Is.Empty);
        Assert.That(MaterialHarness.FindPaths(material.Passes[0], a.ShaderClass!), Has.Count.EqualTo(1));
    }

    /// <summary>
    /// A material with several passes (thin glass: transmittance and reflectance): every pass has parameters of its own, the node generates once per pass
    /// and creates a source per pass.
    /// If Stride generated once for all passes, the pins would be subscribed to one pass only.
    /// </summary>
    [Test]
    public void Stride_ANodeInAMaterialWithSeveralPassesGeneratesOncePerPassWithTheParametersOfThePass()
    {
        var node = new ShaderFXExtensionInstance("ShaderFXPixelAddition_PerMaterial_ShaderFX");
        var descriptor = MaterialHarness.NewDescriptor(new VLMaterialEmissiveFeature { PixelAddition = node.Output });
        descriptor.Attributes.Specular = new MaterialMetalnessMapFeature(new ComputeFloat(0));
        descriptor.Attributes.SpecularModel = new MaterialSpecularThinGlassModelFeature();
        var material = MaterialHarness.CreateMaterial(descriptor);

        Assert.That(material.Passes, Has.Count.EqualTo(2));
        Assert.That(node.ParameterCollections, Has.Count.EqualTo(2));
        Assert.That(node.ParameterCollections, Is.EqualTo(material.Passes.Select(p => p.Parameters)).Using<ParameterCollection>((x, y) => ReferenceEquals(x, y) ? 0 : 1));
        Assert.That(MaterialHarness.FindPaths(material.Passes[1], node.ShaderClass!), Has.Count.EqualTo(1));
        Assert.That(MaterialHarness.FindPaths(material.Passes[0], node.ShaderClass!), Is.Empty, "the source of the second pass is not in the first");
    }
}
