using NUnit.Framework;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using VL.Stride.Effects.TextureFX;
using VL.Stride.Rendering;
using VL.Stride.Rendering.Materials;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// ShaderFX nodes with uniforms in materials, drawn through the mesh pipeline of vvvv (<see cref="RenderHarness"/>) and read back from the render target:
/// what reaches the GPU, not what the parameters of the pass hold. The renderer uploads what the effect declares in its group <c>PerMaterial</c>:
/// values in <c>cbuffer PerMaterial</c>, textures and samplers in <c>rgroup PerMaterial</c>. Everything else stays at its default.
/// </summary>
[TestFixture]
public class MaterialRenderTests
{
    const string PlainShader = "ShaderFXColor_Plain_ShaderFX";
    const string PerMaterialShader = "ShaderFXColor_PerMaterial_ShaderFX";
    const string ColorShader = "ShaderFXColorWithInt_PerMaterial_ShaderFX";
    const string FloatShader = "ShaderFXFloatWithInt_PerMaterial_ShaderFX";
    const string ExtensionShader = "ShaderFXExtension_PerMaterial_ShaderFX";
    const string ExtensionComposeShader = "ShaderFXExtensionCompose_PerMaterial_ShaderFX";
    const string PixelAdditionShader = "ShaderFXPixelAddition_PerMaterial_ShaderFX";

    static readonly Vector4 ValueA = new(0.25f, 0.5f, 0.75f, 1);
    static readonly Vector4 ValueB = new(0.75f, 0.5f, 0.25f, 1);

    RenderHarness harness = null!;

    [SetUp]
    public void SetUp() => harness = new RenderHarness();

    [TearDown]
    public void TearDown() => harness.Dispose();

    /// <summary>A material whose surface is the emissive color only, drawn from both sides. Without lights nothing else adds to the pixel.</summary>
    static MaterialDescriptor Descriptor(IMaterialEmissiveFeature emissive) => MaterialHarness.NewDescriptor(emissive, drawBothSides: true);

    static Material EmissiveMaterial(ShaderFXInstance<Color4> node) =>
        MaterialHarness.CreateMaterial(Descriptor(new MaterialEmissiveMapFeature(MaterialHarness.ToComputeColor(node.Output))));

    static Material ExtensionMaterial(IComputeNode output) =>
        MaterialHarness.CreateMaterial(Descriptor(new VLMaterialEmissiveFeature { MaterialExtension = output }));

    /// <summary>The pipeline works at all: an emissive constant comes out as the pixel.</summary>
    [Test]
    public void Baseline_ConstantEmissiveColorIsRendered()
    {
        var material = MaterialHarness.CreateMaterial(Descriptor(
            new MaterialEmissiveMapFeature(new ComputeColor(new Color4(0.25f, 0.5f, 0.75f, 1)))));
        harness.AddQuad(material);
        var pixel = harness.Render();
        // Stride treats a constant color as sRGB and converts it to linear for a linear device
        var linear = new Color4(0.25f, 0.5f, 0.75f, 1).ToLinear();
        RenderHarness.AssertPixel(pixel, new Vector4(linear.R, linear.G, linear.B, 1));
    }

    /// <summary>A color in a material input: the variable is in <c>cbuffer PerMaterial</c>, the value is uploaded, also after it changed.</summary>
    [Test]
    public void ColorInMaterialInput_ReachesTheGpu_AlsoAfterTheValueChanged()
    {
        var node = new ShaderFXInstance<Color4>(PerMaterialShader);
        harness.AddQuad(EmissiveMaterial(node));

        node.Set("MyColor", ValueA);
        RenderHarness.AssertPixel(harness.Render(), ValueA, "first value");
        node.Set("MyColor", ValueB);
        RenderHarness.AssertPixel(harness.Render(), ValueB, "changed value");
    }

    /// <summary>Two instances of the shader in two materials, drawn side by side in one frame: each gets its own value.</summary>
    [Test]
    public void TwoInstances_EachGetsItsValue()
    {
        var a = new ShaderFXInstance<Color4>(PerMaterialShader);
        var b = new ShaderFXInstance<Color4>(PerMaterialShader);
        a.Set("MyColor", ValueA);
        b.Set("MyColor", ValueB);
        harness.AddQuad(EmissiveMaterial(a), xCenter: -0.5f, xScale: 0.5f);
        harness.AddQuad(EmissiveMaterial(b), xCenter: 0.5f, xScale: 0.5f);

        var pixels = harness.RenderAll();
        RenderHarness.AssertPixel(RenderHarness.Pixel(pixels, 0), ValueA, "left (a)");
        RenderHarness.AssertPixel(RenderHarness.Pixel(pixels, 3), ValueB, "right (b)");
    }

    /// <summary>Two meshes which share one material, next to a mesh with another instance.</summary>
    [Test]
    public void TwoMeshesOfOneMaterialAndAnotherInstance()
    {
        var a = new ShaderFXInstance<Color4>(PerMaterialShader);
        var b = new ShaderFXInstance<Color4>(PerMaterialShader);
        a.Set("MyColor", ValueA);
        b.Set("MyColor", ValueB);
        var materialA = EmissiveMaterial(a);
        harness.AddQuad(materialA, xCenter: -0.75f, xScale: 0.25f);
        harness.AddQuad(materialA, xCenter: -0.25f, xScale: 0.25f);
        harness.AddQuad(EmissiveMaterial(b), xCenter: 0.5f, xScale: 0.5f);

        var pixels = harness.RenderAll();
        RenderHarness.AssertPixel(RenderHarness.Pixel(pixels, 0), ValueA, "a, first mesh");
        RenderHarness.AssertPixel(RenderHarness.Pixel(pixels, 1), ValueA, "a, second mesh");
        RenderHarness.AssertPixel(RenderHarness.Pixel(pixels, 3), ValueB, "b");
    }

    /// <summary>A scalar in a material input (the intensity of the emissive color, which is white).</summary>
    [Test]
    public void ScalarInMaterialInput_ReachesTheGpu()
    {
        var node = new ShaderFXInstance<float>(FloatShader);
        var descriptor = Descriptor(new MaterialEmissiveMapFeature(new ComputeColor(Color.White)) { Intensity = MaterialHarness.ToComputeScalar(node.Output) });
        harness.AddQuad(MaterialHarness.CreateMaterial(descriptor));

        node.Set("MyFloat", 0.25f);
        node.Set("MyInt", 1); // adds 0.125
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.375f, 0.375f, 0.375f, 1), "first value");
        node.Set("MyFloat", 0.5f);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.625f, 0.625f, 0.625f, 1), "changed value");
    }

    /// <summary>An int and a color in one shader, the color pin converts to the color space of the device.</summary>
    [Test]
    public void IntAndColorInMaterialInput_ReachTheGpu()
    {
        var node = new ShaderFXInstance<Color4>(ColorShader);
        harness.AddQuad(EmissiveMaterial(node));
        node.Set("MyColor", ValueA);
        node.Set("MyInt", 2);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.5f, 0.5f, 0.75f, 1), "first value");
        node.Set("MyInt", 4);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.75f, 0.5f, 0.75f, 1), "changed value");
    }

    /// <summary>
    /// MaterialExtension: the shader is mixed into the root of the effect and writes the color target. It doesn't read it: in the effect the node compiles
    /// on its own for its pins nothing writes the target before, and Stride 4.4 doesn't compile reading <c>SV_Target</c> as an input of the pixel shader.
    /// </summary>
    [Test]
    public void MaterialExtension_ReachesTheGpu()
    {
        var node = new ShaderFXExtensionInstance(ExtensionShader);
        harness.AddQuad(ExtensionMaterial(node.Output));
        node.Set("MyColor", new Vector4(0.25f, 0.5f, 0.75f, 1));
        node.Set("MyInt", 1);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.25f, 0.5f, 0.75f, 1), "first value");
        node.Set("MyColor", new Vector4(0.5f, 0.25f, 0.125f, 1));
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.5f, 0.25f, 0.125f, 1), "changed value");
    }

    /// <summary>MaterialExtension with a composition pin: the node and the instance plugged into it both have their variables.</summary>
    [Test]
    public void MaterialExtensionWithCompositionPin_ReachesTheGpu()
    {
        var node = new ShaderFXExtensionInstance(ExtensionComposeShader);
        var input = new ShaderFXInstance<Vector4>("ShaderFXFloat4_PerMaterial_ShaderFX");
        node.Set("Left", input.Output);
        harness.AddQuad(ExtensionMaterial(node.Output));
        node.Set("MyColor", new Vector4(0.25f, 0.125f, 0, 0));
        node.Set("MyInt", 1);
        input.Set("MyColor", new Vector4(0.25f, 0.25f, 0.5f, 1));
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.5f, 0.375f, 0.5f, 1), "first value");
        input.Set("MyColor", new Vector4(0, 0, 0.25f, 1));
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.25f, 0.125f, 0.25f, 1), "input changed");
    }

    [Test]
    public void PixelAddition_ReachesTheGpu()
    {
        var node = new ShaderFXExtensionInstance(PixelAdditionShader);
        // The addition adds to the emissive stream, which only a material which has an emissive feature turns into a color
        harness.AddQuad(MaterialHarness.CreateMaterial(Descriptor(new VLMaterialEmissiveFeature
        {
            PixelAddition = node.Output,
            MaterialEmissiveFeature = new MaterialEmissiveMapFeature(new ComputeColor(Color.Black)),
        })));
        node.Set("MyColor", new Vector4(0.25f, 0.5f, 0.75f, 1));
        node.Set("MyInt", 1);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.25f, 0.5f, 0.75f, 1), "first value");
        node.Set("MyColor", new Vector4(0.5f, 0.25f, 0.125f, 1));
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.5f, 0.25f, 0.125f, 1), "changed value");
    }

    /// <summary>A material layer with a node of its own: the layer's emissive color is blended with the one of the material.</summary>
    [Test]
    public void MaterialLayer_BothInstancesReachTheGpu()
    {
        var a = new ShaderFXInstance<Color4>(PerMaterialShader);
        var b = new ShaderFXInstance<Color4>(PerMaterialShader);
        a.Set("MyColor", new Vector4(0.25f, 0.5f, 0, 1));
        b.Set("MyColor", new Vector4(0.75f, 0.5f, 1, 1));
        var layer = EmissiveMaterial(b);
        var descriptor = Descriptor(new MaterialEmissiveMapFeature(MaterialHarness.ToComputeColor(a.Output)));
        descriptor.Layers.Add(new MaterialBlendLayer { Material = layer, BlendMap = new ComputeFloat(0.5f) });
        harness.AddQuad(MaterialHarness.CreateMaterial(descriptor));

        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.5f, 0.5f, 0.5f, 1), "average of both");
        b.Set("MyColor", new Vector4(0.25f, 0.5f, 0, 1));
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0.25f, 0.5f, 0, 1), "layer changed");
    }

    [Test]
    public void TextureAndSamplerInRGroupPerMaterial_ReachTheGpu()
    {
        var node = new ShaderFXInstance<Color4>("ShaderFXColorTexture_RGroup_ShaderFX");
        var device = StrideHarness.GraphicsDevice;
        using var red = Texture.New2D(device, 1, 1, PixelFormat.R8G8B8A8_UNorm, new[] { new Color(255, 0, 0, 255) });
        using var green = Texture.New2D(device, 1, 1, PixelFormat.R8G8B8A8_UNorm, new[] { new Color(0, 255, 0, 255) });
        node.Set("MyTexture", red);
        node.Set("MySampler", device.SamplerStates.PointClamp);
        harness.AddQuad(EmissiveMaterial(node));
        RenderHarness.AssertPixel(harness.Render(), new Vector4(1, 0, 0, 1), "red texture");
        node.Set("MyTexture", green);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0, 1, 0, 1), "changed texture");
    }

    [Test]
    public void EnumAndColorInCBufferPerMaterial_ReachTheGpu()
    {
        var node = new ShaderFXInstance<Color4>("ShaderFXColorEnumTint_PerMaterial_ShaderFX");
        harness.AddQuad(EmissiveMaterial(node));
        var tint = new Color4(0.25f, 0.5f, 0.5f, 1);
        var linear = StrideHarness.GraphicsDevice.ColorSpace == ColorSpace.Linear ? tint.ToLinear() : tint;

        node.Set("MyTint", tint);
        node.Set("MyEnum", ResizeInterpolationType.Linear);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(linear.R + (int)ResizeInterpolationType.Linear * 0.125f, linear.G, linear.B, 1), "first");
        node.Set("MyEnum", ResizeInterpolationType.CubicBSpline);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(linear.R + (int)ResizeInterpolationType.CubicBSpline * 0.125f, linear.G, linear.B, 1), "changed enum");
    }

    // What does not reach the GPU. These pin behavior of Stride and its renderer which the warning of the node is built on.

    /// <summary>
    /// A plain uniform lands in the constant buffer <c>Globals</c> which nothing fills from the material: the default (0) is rendered.
    /// If the renderer starts to upload these variables, the warning of the node about them is wrong and has to go.
    /// </summary>
    [Test, Category("StrideFacts")]
    public void Stride_PlainUniform_RendersTheDefault()
    {
        var node = new ShaderFXInstance<Color4>(PlainShader);
        harness.AddQuad(EmissiveMaterial(node));
        node.Set("MyColor", ValueA);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0, 0, 0, 1), "plain uniform");
    }

    /// <summary>A stage variable outside of any cbuffer block lands in <c>Globals</c> like the plain ones. If that changes, the warning about stage variables is wrong.</summary>
    [Test, Category("StrideFacts")]
    public void Stride_StageUniformOutsideOfPerMaterial_RendersTheDefault()
    {
        var node = new ShaderFXInstance<Color4>("ShaderFXColor_Stage_ShaderFX");
        harness.AddQuad(EmissiveMaterial(node));
        node.Set("MyColor", ValueA);
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0, 0, 0, 1), "stage variable");
    }

    /// <summary>A plain texture and sampler are resources of the group <c>PerFrame</c>, not of <c>PerMaterial</c>. If the renderer fills that group from the material, the warning about textures is wrong.</summary>
    [Test, Category("StrideFacts")]
    public void Stride_PlainTexture_RendersTheDefault()
    {
        AssertTextureRendersBlack("ShaderFXColorTexture_Plain_ShaderFX");
    }

    /// <summary>
    /// Stride 4.4 doesn't compile a texture inside <c>cbuffer PerMaterial</c>: SPIR-V has no textures in a struct. Up to Stride 4.3 the block only grouped
    /// the values and the resources ended up in <c>PerFrame</c>. If Stride compiles it again, check where they end up: <c>IsOutsideMaterialGroup</c>
    /// counts resources in a cbuffer as outside of the material group.
    /// </summary>
    [Test, Category("StrideFacts")]
    public void Stride_TextureInCBufferPerMaterial_DoesNotCompile()
    {
        const string shader = "ShaderFXColorTexture_InCBuffer_ShaderFX";
        var (effect, messages, _) = EffectShaderNodes.CreateEffectInstance("ShaderFXEffect", shader, StrideHarness.GetShaderMetadata(shader), StrideHarness.Services, StrideHarness.GraphicsDevice);
        effect?.Dispose();
        Assert.That(messages.Single().Text, Does.Contain("opaque type"));
    }

    void AssertTextureRendersBlack(string shader)
    {
        var node = new ShaderFXInstance<Color4>(shader);
        var device = StrideHarness.GraphicsDevice;
        using var red = Texture.New2D(device, 1, 1, PixelFormat.R8G8B8A8_UNorm, new[] { new Color(255, 0, 0, 255) });
        node.Set("MyTexture", red);
        node.Set("MySampler", device.SamplerStates.PointClamp);
        harness.AddQuad(EmissiveMaterial(node));
        RenderHarness.AssertPixel(harness.Render(), new Vector4(0, 0, 0, 1), "texture outside of the group");
    }
}
