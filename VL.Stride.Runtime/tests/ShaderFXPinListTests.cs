using NUnit.Framework;
using VL.Stride.Rendering;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The input pins of a ShaderFX node: names, types and order, as the node factory creates them.
/// </summary>
[TestFixture]
public class ShaderFXPinListTests : StrideTestFixture
{
    static string[] Describe(string shaderName) =>
        ShaderFXPinDescriptions.Create(shaderName, StrideHarness.GetShaderMetadata(shaderName))
            .Select(d => $"{d.Name}: {d.Type.Name} [{d.Key.Name}] path={d.KeyGetsCompositionPath} outside={d.OutsideMaterialGroup}")
            .ToArray();

    /// <summary>
    /// A shader based on a Compute* class: the stand-alone effect never calls Compute, so the pins are the uniforms of the shader.
    /// </summary>
    [Test]
    public void ComputeShaderWithPlainUniforms()
    {
        Assert.That(Describe("ShaderFXFloat4WithInt_Plain_ShaderFX"), Is.EqualTo(new[]
        {
            "My Color: Vector4 [ShaderFXFloat4WithInt_Plain_ShaderFX.MyColor] path=True outside=True",
            "My Int: Int32 [ShaderFXFloat4WithInt_Plain_ShaderFX.MyInt] path=True outside=True",
        }));
    }

    [Test]
    public void ComputeShaderWithColorUniform()
    {
        Assert.That(Describe("ShaderFXFloat4EnumTint_Plain_ShaderFX"), Is.EqualTo(new[]
        {
            "My Enum: ResizeInterpolationType [ShaderFXFloat4EnumTint_Plain_ShaderFX.MyEnum] path=True outside=True",
            "My Tint: Color4 [ShaderFXFloat4EnumTint_Plain_ShaderFX.MyTint] path=True outside=True",
        }));
    }

    /// <summary>
    /// A shader shaped like Sprite_ShaderFX: the color is used by the entry point of the stand-alone effect, so the compiled effect has it too
    /// and the variable gets a pin from each source, the first named like the key, the second prefixed with the shader name.
    /// </summary>
    [Test]
    public void ShaderWithColorUsedByAnEntryPoint()
    {
        Assert.That(Describe("ShaderFXShadingColor_Plain_ShaderFX"), Is.EqualTo(new[]
        {
            "My Shading Color: Color4 [ShaderFXShadingColor_Plain_ShaderFX.MyShadingColor] path=True outside=True",
            "Shading Color 0: SetVar`1 [ShadingColor0] path=False outside=False",
            "ShaderFXShadingColor_Plain_ShaderFX My Shading Color: Color4 [ShaderFXShadingColor_Plain_ShaderFX.MyShadingColor] path=True outside=True",
        }));
    }

    /// <summary>
    /// Whether the variable is in the group the renderer of materials uploads: values in <c>cbuffer PerMaterial</c>, resources in <c>rgroup PerMaterial</c>.
    /// A texture inside the cbuffer block is not.
    /// </summary>
    [Test]
    public void VariablesInTheGroupOfTheMaterial()
    {
        Assert.That(Describe("ShaderFXColor_PerMaterial_ShaderFX"), Is.EqualTo(new[]
        {
            "My Color: Vector4 [ShaderFXColor_PerMaterial_ShaderFX.MyColor] path=True outside=False",
        }));
        Assert.That(Describe("ShaderFXColorEnumTint_PerMaterial_ShaderFX"), Is.EqualTo(new[]
        {
            "My Enum: ResizeInterpolationType [ShaderFXColorEnumTint_PerMaterial_ShaderFX.MyEnum] path=True outside=False",
            "My Tint: Color4 [ShaderFXColorEnumTint_PerMaterial_ShaderFX.MyTint] path=True outside=False",
        }));
        Assert.That(Describe("ShaderFXColorTexture_RGroup_ShaderFX"), Is.EqualTo(new[]
        {
            "My Texture: Texture [ShaderFXColorTexture_RGroup_ShaderFX.MyTexture] path=True outside=False",
            "My Sampler: SamplerState [ShaderFXColorTexture_RGroup_ShaderFX.MySampler] path=True outside=False",
        }));
    }

    [Test]
    public void VariablesOutsideTheGroupOfTheMaterial()
    {
        Assert.That(Describe("ShaderFXColorWithInt_MixedGroup_ShaderFX"), Is.EqualTo(new[]
        {
            "My Color: Vector4 [ShaderFXColorWithInt_MixedGroup_ShaderFX.MyColor] path=True outside=False",
            "My Int: Int32 [ShaderFXColorWithInt_MixedGroup_ShaderFX.MyInt] path=True outside=True",
        }));
        Assert.That(Describe("ShaderFXColorTexture_InCBuffer_ShaderFX"), Is.EqualTo(new[]
        {
            "My Texture: Texture [ShaderFXColorTexture_InCBuffer_ShaderFX.MyTexture] path=True outside=True",
            "My Sampler: SamplerState [ShaderFXColorTexture_InCBuffer_ShaderFX.MySampler] path=True outside=True",
        }));
        Assert.That(Describe("ShaderFXColor_Stage_ShaderFX"), Is.EqualTo(new[]
        {
            "My Color: Vector4 [ShaderFXColor_Stage_ShaderFX.MyColor] path=False outside=True",
        }));
    }
}
