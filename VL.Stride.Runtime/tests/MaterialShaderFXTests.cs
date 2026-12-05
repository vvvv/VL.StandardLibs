using NUnit.Framework;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using VL.Stride.Rendering;
using VL.Stride.Rendering.Materials;
using VL.Stride.Shaders.ShaderFX;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The pins of ShaderFX nodes which end up in a material, asserted on the parameters of the pass: the compiled effect of a pass reads variables, the renderer
/// uploads the ones in the group PerMaterial, the parameters of the pass have to hold the values of the pins under the keys of these variables.
/// Only the cases <see cref="MaterialRenderTests"/> can't draw are here: the vertex stage, tessellation, several passes, a color used by an entry point and
/// a material used as layer of another.
/// </summary>
[TestFixture]
public class MaterialShaderFXTests : StrideTestFixture
{
    const string ColorShader = "ShaderFXColorWithInt_PerMaterial_ShaderFX";
    const string TessellationShader = "ShaderFXTessellation_PerMaterial_ShaderFX";

    /// <summary>
    /// The compiled effect reads one variable per place of the shader in the effect. Asserts that the parameters of the pass hold the given values under the keys
    /// of these variables, in the order of the keys.
    /// </summary>
    static void AssertPassHasValues(MaterialPass pass, EffectInstance effect, string shader, string variable, params object[] expected)
    {
        var variables = StrideHarness.GetCompiledVariables(effect, shader, variable, pass.Parameters).OrderBy(v => v.Key, StringComparer.Ordinal).ToList();
        var description = $"{string.Join("; ", variables.Select(v => $"{v.Key} = {v.Value}"))}";
        Assert.That(variables, Has.Count.EqualTo(expected.Length), $"variables of the compiled effect: {description}");
        Assert.Multiple(() =>
        {
            for (int i = 0; i < expected.Length; i++)
                MaterialHarness.AssertUploaded(effect, variables[i].Key, variables[i].Value, expected[i]);
        });
    }

    /// <summary>
    /// For every instance: the keys of its variable are the places its source object has in the mixin tree of the effect, and the parameters of the pass hold the
    /// expected value under each of them. The keys of the shaders of the instances together are exactly the keys the compiled effect reads.
    /// </summary>
    static void AssertInstancesHaveValues(MaterialPass pass, EffectInstance effect, string variable, params (IShaderFXInstance Instance, object Expected)[] expected)
    {
        var mixin = MaterialHarness.GenerateEffectMixin(pass);
        Assert.Multiple(() =>
        {
            foreach (var shaderGroup in expected.GroupBy(e => e.Instance.ShaderName))
            {
                var shader = shaderGroup.Key;
                var compiled = StrideHarness.GetCompiledVariables(effect, shader, variable, pass.Parameters).ToDictionary(v => v.Key, v => v.Value);
                var derived = new Dictionary<string, object>();
                foreach (var (instance, value) in shaderGroup)
                {
                    var paths = MaterialHarness.FindPaths(mixin, instance.ShaderClass!);
                    Assert.That(paths, Is.Not.Empty, $"{shader}: the source of an instance is not in the tree of the effect");
                    foreach (var path in paths)
                        derived[$"{shader}.{variable}{path}"] = value;
                }

                Assert.That(derived.Keys, Is.EquivalentTo(compiled.Keys), $"{shader}.{variable}: keys of the places in the tree vs. keys the compiled effect reads");
                foreach (var (key, value) in derived)
                {
                    if (compiled.TryGetValue(key, out var actual))
                        MaterialHarness.AssertUploaded(effect, key, actual, value);
                }
            }
        });
    }

    static (MaterialPass Pass, EffectInstance Effect) CreateExtensionMaterial(IComputeNode output)
    {
        var material = MaterialHarness.CreateMaterial(MaterialHarness.NewDescriptor(new VLMaterialEmissiveFeature { MaterialExtension = output }));
        return (material.Passes[0], MaterialHarness.CompileEffect(material.Passes[0]));
    }

    /// <summary>
    /// A color which is not stage and is used by an entry point of the shader, shaped like Sprite_ShaderFX: the compiled stand-alone effect has the
    /// variable too, so it gets a second pin. Both pins are color pins whose keys get the (empty) composition path of the extension.
    /// </summary>
    [Test]
    public void MaterialExtensionWithColorUsedByAnEntryPoint_ColorPinReachesTheVariable()
    {
        const string shader = "ShaderFXShadingColor_PerMaterial_ShaderFX";
        var node = new ShaderFXExtensionInstance(shader);
        var (pass, effect) = CreateExtensionMaterial(node.Output);
        var colorSpace = StrideHarness.GraphicsDevice.ColorSpace;

        var color = new Color4(0.5f, 0.25f, 0.75f, 1);
        node.Set("MyShadingColor", color);
        AssertPassHasValues(pass, effect, shader, "MyShadingColor", color.ToColorSpace(colorSpace));

        color = new Color4(0.9f, 0.8f, 0.7f, 0.6f);
        node.Set("MyShadingColor", color);
        AssertPassHasValues(pass, effect, shader, "MyShadingColor", color.ToColorSpace(colorSpace));
    }

    /// <summary>
    /// An array used by an entry point of the shader: the compiled stand-alone effect has it with a count above 1, so the variable gets an array pin
    /// whose key gets the composition path like any other.
    /// </summary>
    [Test]
    public void MaterialExtensionWithArrayUsedByAnEntryPoint_ArrayPinReachesTheVariable()
    {
        const string shader = "ShaderFXShadingColorArray_PerMaterial_ShaderFX";
        var node = new ShaderFXExtensionInstance(shader);
        var (pass, effect) = CreateExtensionMaterial(node.Output);

        var colors = new[] { new Vector4(1, 2, 3, 4), new Vector4(5, 6, 7, 8), new Vector4(9, 10, 11, 12), new Vector4(13, 14, 15, 16) };
        node.Set("MyColors", colors);
        var variables = StrideHarness.GetCompiledVariables(effect, shader, "MyColors", pass.Parameters);
        Assert.That(variables, Has.Count.EqualTo(1));
        var key = (ValueParameterKey<Vector4>)pass.Parameters.ParameterKeyInfos.Single(i => i.Key.Name == variables[0].Key).Key;
        Assert.That(pass.Parameters.GetValues(key).ToArray(), Is.EqualTo(colors));
    }

    [Test]
    public void VertexAddition_UniformPinsReachTheVariables()
    {
        const string shader = "ShaderFXVertexAddition_PerMaterial_ShaderFX";
        var node = new ShaderFXExtensionInstance(shader);
        var material = MaterialHarness.CreateMaterial(MaterialHarness.NewDescriptor(new VLMaterialEmissiveFeature { VertexAddition = node.Output }));
        var pass = material.Passes[0];
        var effect = MaterialHarness.CompileEffect(pass);

        node.Set("MyColor", new Vector4(1, 2, 3, 4));
        node.Set("MyInt", 10);
        AssertPassHasValues(pass, effect, shader, "MyColor", new Vector4(1, 2, 3, 4));
        AssertPassHasValues(pass, effect, shader, "MyInt", 10);

        node.Set("MyColor", new Vector4(5, 6, 7, 8));
        AssertPassHasValues(pass, effect, shader, "MyColor", new Vector4(5, 6, 7, 8));
    }

    /// <summary>
    /// <c>VLMaterialTessellationFeature</c> (the TessellationExtension of the material node) and <c>MaterialCustomTessellationFeature</c> (TessellationShader)
    /// put the shader into <c>MaterialKeys.TessellationShader</c>, which the effect mixes into the root of the effect.
    /// </summary>
    [TestCase(false, TestName = "TessellationExtension")]
    [TestCase(true, TestName = "CustomTessellation")]
    public void Tessellation_UniformPinsReachTheVariables(bool custom)
    {
        var node = new ShaderFXExtensionInstance(TessellationShader);
        var descriptor = MaterialHarness.NewDescriptor();
        descriptor.Attributes.Tessellation = custom
            ? new MaterialCustomTessellationFeature { TessellationShader = node.Output, TessellationStream = "MaterialStream" }
            : new VLMaterialTessellationFeature
            {
                MaterialTessellationFeature = new MaterialTessellationFlatFeature(),
                MaterialExtension = node.Output,
                MaterialTessellationStream = "MaterialStream",
            };
        var material = MaterialHarness.CreateMaterial(descriptor);
        var pass = material.Passes[0];
        var effect = MaterialHarness.CompileEffect(pass);

        node.Set("MyColor", new Vector4(1, 2, 3, 4));
        node.Set("MyInt", 10);
        AssertPassHasValues(pass, effect, TessellationShader, "MyColor", new Vector4(1, 2, 3, 4));
        AssertPassHasValues(pass, effect, TessellationShader, "MyInt", 10);

        node.Set("MyColor", new Vector4(5, 6, 7, 8));
        AssertPassHasValues(pass, effect, TessellationShader, "MyColor", new Vector4(5, 6, 7, 8));
    }

    /// <summary>
    /// A material with several passes (thin glass) generates the node once per pass: the one pin has to serve the parameters of every pass.
    /// </summary>
    [Test]
    public void SeveralPasses_UniformPinsReachTheVariablesInEveryPass()
    {
        const string shader = "ShaderFXPixelAddition_PerMaterial_ShaderFX";
        var node = new ShaderFXExtensionInstance(shader);
        var descriptor = MaterialHarness.NewDescriptor(new VLMaterialEmissiveFeature { PixelAddition = node.Output });
        descriptor.Attributes.Specular = new MaterialMetalnessMapFeature(new ComputeFloat(0));
        descriptor.Attributes.SpecularModel = new MaterialSpecularThinGlassModelFeature();
        var material = MaterialHarness.CreateMaterial(descriptor);
        Assert.That(material.Passes, Has.Count.EqualTo(2));
        var effects = material.Passes.Select(MaterialHarness.CompileEffect).ToList();

        node.Set("MyColor", new Vector4(5, 6, 7, 8));
        node.Set("MyInt", 10);
        Assert.Multiple(() =>
        {
            for (int i = 0; i < effects.Count; i++)
            {
                AssertPassHasValues(material.Passes[i], effects[i], shader, "MyColor", new Vector4(5, 6, 7, 8));
                AssertPassHasValues(material.Passes[i], effects[i], shader, "MyInt", 10);
            }
        });
    }

    /// <summary>
    /// A material created on its own which is then used as a layer of another material (the Material pin of the layer node): each creation has its own
    /// context and resolves its own passes, so both materials get the values.
    /// </summary>
    [Test]
    public void AMaterialUsedAsLayerOfAnotherOne_BothGetTheValuesOfTheirPins()
    {
        var a = new ShaderFXInstance<Color4>(ColorShader);
        var b = new ShaderFXInstance<Color4>(ColorShader);
        var layer = MaterialHarness.CreateMaterial(MaterialHarness.NewDescriptor(diffuse: MaterialHarness.ToComputeColor(b.Output)));
        var layerEffect = MaterialHarness.CompileEffect(layer.Passes[0]);
        var descriptor = MaterialHarness.NewDescriptor(diffuse: MaterialHarness.ToComputeColor(a.Output));
        descriptor.Layers.Add(new MaterialBlendLayer { Material = layer, BlendMap = new ComputeFloat(0.5f) });
        var outer = MaterialHarness.CreateMaterial(descriptor);
        var outerEffect = MaterialHarness.CompileEffect(outer.Passes[0]);

        a.Set("MyColor", new Vector4(1, 2, 3, 4));
        b.Set("MyColor", new Vector4(5, 6, 7, 8));
        // The layer on its own
        AssertPassHasValues(layer.Passes[0], layerEffect, ColorShader, "MyColor", new Vector4(5, 6, 7, 8));
        // The outer material holds both
        AssertInstancesHaveValues(outer.Passes[0], outerEffect, "MyColor", (a, new Vector4(1, 2, 3, 4)), (b, new Vector4(5, 6, 7, 8)));

        b.Set("MyColor", new Vector4(9, 9, 9, 9));
        AssertPassHasValues(layer.Passes[0], layerEffect, ColorShader, "MyColor", new Vector4(9, 9, 9, 9));
        AssertInstancesHaveValues(outer.Passes[0], outerEffect, "MyColor", (a, new Vector4(1, 2, 3, 4)), (b, new Vector4(9, 9, 9, 9)));
    }
}
