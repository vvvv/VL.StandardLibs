using NUnit.Framework;
using Stride.Core.Mathematics;
using VL.Stride.Effects.TextureFX;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Shaders;
using Stride.Shaders.Compiler;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// A ShaderFX shader with a plain uniform gets a pin on its node. The value of the pin has to arrive at the variable the compiled effect reads.
/// </summary>
[TestFixture]
public class ShaderFXUniformTests : StrideTestFixture
{
    /// <summary>
    /// A variable of a shader used as a composition gets the path of the composition appended to its key, unless it is a stage variable.
    /// If Stride stops doing that, the pins of non-stage variables (subscribed by <c>ShaderGraph.ResolveCompositionPaths</c> with the path) miss their variables.
    /// </summary>
    [Test, Category("StrideFacts")]
    public void Stride_AppendsCompositionPathToKeysOfNonStageVariables()
    {
        var compiledKeys = new Dictionary<string, List<string>>();
        foreach (var shader in new[] { ShaderFXGraphs.PlainShader, ShaderFXGraphs.StageShader })
        {
            var mixin = new ShaderMixinSource { Name = "Mixer_" + shader };
            mixin.Mixins.Add(new ShaderClassSource("ShaderFXMixerRoot"));
            mixin.AddComposition("A", new ShaderClassSource(shader));
            mixin.AddComposition("B", new ShaderClassSource(shader));

            var effectParameters = new EffectCompilerParameters { Platform = GraphicsPlatform.Direct3D11, Profile = GraphicsProfile.Level_11_0 };
            var result = StrideHarness.EffectSystem.Compiler.Compile(mixin, new CompilerParameters { EffectParameters = effectParameters }).Bytecode.WaitForResult();
            Assert.That(result.CompilationLog.HasErrors, Is.False, string.Join(Environment.NewLine, result.CompilationLog.Messages));

            compiledKeys[shader] = result.Bytecode!.Reflection.ConstantBuffers
                .SelectMany(cb => cb.Members)
                .Select(m => m.KeyInfo.KeyName)
                .Where(k => k.StartsWith(shader + ".MyColor"))
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();
        }

        Assert.That(compiledKeys[ShaderFXGraphs.PlainShader], Is.EqualTo(new[] { $"{ShaderFXGraphs.PlainShader}.MyColor.A", $"{ShaderFXGraphs.PlainShader}.MyColor.B" }),
            "non-stage variable: one variable per composition, the path is appended");
        Assert.That(compiledKeys[ShaderFXGraphs.StageShader], Is.EqualTo(new[] { $"{ShaderFXGraphs.StageShader}.MyColor" }),
            "stage variable: one variable for all compositions, no path");
    }

    [Test]
    public void UniformPinsReachTheVariablesOfTheirInstance([Values] GraphRoot root)
    {
        var shader = ShaderFXGraphs.GetPlainShader(root);
        var effect = ShaderFXGraphs.Compose(root, shader, out var a, out var b);

        // The graph was composed with the default values, the effect compiled: now the user changes the pins
        a.Set("MyColor", new Vector4(1, 2, 3, 4));
        b.Set("MyColor", new Vector4(5, 6, 7, 8));
        a.Set("MyInt", 10);
        b.Set("MyInt", 20);
        AssertInstancesHaveValues(root, effect, shader, "MyColor", new Vector4(1, 2, 3, 4), new Vector4(5, 6, 7, 8));
        AssertInstancesHaveValues(root, effect, shader, "MyInt", 10, 20);

        // and once more
        a.Set("MyColor", new Vector4(9, 9, 9, 9));
        b.Set("MyColor", new Vector4(-1, -2, -3, -4));
        a.Set("MyInt", 30);
        b.Set("MyInt", 40);
        AssertInstancesHaveValues(root, effect, shader, "MyColor", new Vector4(9, 9, 9, 9), new Vector4(-1, -2, -3, -4));
        AssertInstancesHaveValues(root, effect, shader, "MyInt", 30, 40);
    }

    [Test]
    public void UniformPinsSetBeforeTheGraphIsComposedReachTheVariablesOfTheirInstance([Values] GraphRoot root)
    {
        // The pins get their values before the effect is compiled: tracking the parameter collection of the graph has to upload them
        var shader = ShaderFXGraphs.GetPlainShader(root);
        var effect = ShaderFXGraphs.Compose(root, shader, out var a, out var b, configure: (x, y) =>
        {
            x.Set("MyColor", new Vector4(1, 1, 1, 1));
            y.Set("MyColor", new Vector4(2, 2, 2, 2));
        });

        AssertInstancesHaveValues(root, effect, shader, "MyColor", new Vector4(1, 1, 1, 1), new Vector4(2, 2, 2, 2));
    }

    /// <summary>
    /// A stage variable is one variable for all instances, its key has no composition path: the pins write to it directly.
    /// </summary>
    [TestCaseSource(nameof(StageCases))]
    public void StageUniformPinsReachTheOneVariable(string shader, string variable, object first, object second)
    {
        var effect = ShaderFXGraphs.Compose(GraphRoot.TextureFX, shader, out var a, out var b);

        foreach (var value in new[] { first, second })
        {
            a.Set(variable, value);
            b.Set(variable, value);
            var variables = StrideHarness.GetCompiledVariables(effect, shader, variable);
            Assert.That(variables.Select(v => v.Key), Is.EqualTo(new[] { $"{shader}.{variable}" }));
            Assert.That(variables[0].Value, Is.EqualTo(ExpectedInEffect(value)));
        }
    }

    static IEnumerable<TestCaseData> StageCases()
    {
        yield return new TestCaseData(ShaderFXGraphs.StageShader, "MyColor", new Vector4(1, 2, 3, 4), new Vector4(5, 6, 7, 8)).SetName("Vector4");
        yield return new TestCaseData(EnumColorStageShader, "MyEnum", ResizeInterpolationType.CubicBSpline, ResizeInterpolationType.Linear).SetName("Enum");
        yield return new TestCaseData(EnumColorStageShader, "MyTint", new Color4(0.5f, 0.25f, 0.75f, 1), new Color4(0.9f, 0.8f, 0.7f, 0.6f)).SetName("Color");
    }

    /// <summary>What the compiled effect holds for the value of a pin: enums as ints, colors in the color space of the device.</summary>
    static object ExpectedInEffect(object pinValue) => pinValue switch
    {
        Enum e => Convert.ToInt32(e),
        Color4 c => c.ToColorSpace(StrideHarness.GraphicsDevice.ColorSpace),
        _ => pinValue,
    };

    [Test]
    public void UniformPinsOfInstancesPluggedIntoAnEffectNodeReachTheirVariables()
    {
        var shader = ShaderFXGraphs.PlainShader;
        var effect = ShaderFXGraphs.ComposeEffectNode(shader, out var a, out var b);

        a.Set("MyColor", new Vector4(1, 2, 3, 4));
        b.Set("MyColor", new Vector4(5, 6, 7, 8));
        a.Set("MyInt", 10);
        b.Set("MyInt", 20);
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, shader, "MyColor", new Vector4(1, 2, 3, 4), new Vector4(5, 6, 7, 8));
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, shader, "MyInt", 10, 20);

        a.Set("MyColor", new Vector4(9, 9, 9, 9));
        b.Set("MyColor", new Vector4(-1, -2, -3, -4));
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, shader, "MyColor", new Vector4(9, 9, 9, 9), new Vector4(-1, -2, -3, -4));
    }

    [Test]
    public void TextureAndSamplerUniformPinsReachTheirVariables()
    {
        var shader = "ShaderFXFloat4Texture_Plain_ShaderFX";
        var effect = ShaderFXGraphs.Compose(GraphRoot.TextureFX, shader, out var a, out var b);
        var device = StrideHarness.GraphicsDevice;
        using var textureA = Texture.New2D(device, 4, 4, PixelFormat.R8G8B8A8_UNorm, TextureFlags.ShaderResource);
        using var textureB = Texture.New2D(device, 4, 4, PixelFormat.R8G8B8A8_UNorm, TextureFlags.ShaderResource);
        var samplerDescriptionA = new SamplerStateDescription(TextureFilter.Point, TextureAddressMode.Clamp);
        var samplerDescriptionB = new SamplerStateDescription(TextureFilter.Linear, TextureAddressMode.Wrap);
        using var samplerA = SamplerState.New(device, in samplerDescriptionA);
        using var samplerB = SamplerState.New(device, in samplerDescriptionB);

        a.Set("MyTexture", textureA);
        b.Set("MyTexture", textureB);
        a.Set("MySampler", samplerA);
        b.Set("MySampler", samplerB);
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, shader, "MyTexture", textureA, textureB);
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, shader, "MySampler", samplerA, samplerB);
    }

    const string EnumColorShader = "ShaderFXFloat4EnumTint_Plain_ShaderFX";
    const string EnumColorStageShader = "ShaderFXFloat4EnumTint_Stage_ShaderFX";

    [Test]
    public void EnumUniformPinsReachTheVariablesOfTheirInstance()
    {
        var effect = ShaderFXGraphs.Compose(GraphRoot.TextureFX, EnumColorShader, out var a, out var b);

        a.Set("MyEnum", ResizeInterpolationType.Linear);
        b.Set("MyEnum", ResizeInterpolationType.CubicBSpline);
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, EnumColorShader, "MyEnum", (int)ResizeInterpolationType.Linear, (int)ResizeInterpolationType.CubicBSpline);

        a.Set("MyEnum", ResizeInterpolationType.CubicCatmullRom);
        b.Set("MyEnum", ResizeInterpolationType.NearestNeighbor);
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, EnumColorShader, "MyEnum", (int)ResizeInterpolationType.CubicCatmullRom, (int)ResizeInterpolationType.NearestNeighbor);
    }

    [Test]
    public void ColorUniformPinsReachTheVariablesOfTheirInstance()
    {
        var effect = ShaderFXGraphs.Compose(GraphRoot.TextureFX, EnumColorShader, out var a, out var b);

        var colorA = new Color4(0.5f, 0.25f, 0.75f, 1);
        var colorB = new Color4(0.1f, 0.2f, 0.3f, 0.4f);
        a.Set("MyTint", colorA);
        b.Set("MyTint", colorB);
        // The pin converts to the color space of the device
        var colorSpace = StrideHarness.GraphicsDevice.ColorSpace;
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, EnumColorShader, "MyTint", colorA.ToColorSpace(colorSpace), colorB.ToColorSpace(colorSpace));

        colorA = new Color4(0.9f, 0.8f, 0.7f, 0.6f);
        a.Set("MyTint", colorA);
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, EnumColorShader, "MyTint", colorA.ToColorSpace(colorSpace), colorB.ToColorSpace(colorSpace));
    }

    [Test]
    public void AnInstanceUsedTwiceInOneGraphGivesEveryUseTheValueOfThePin()
    {
        var shader = ShaderFXGraphs.PlainShader;
        var effect = ShaderFXGraphs.ComposeInstanceUsedTwice(shader, out var instance);

        instance.Set("MyColor", new Vector4(1, 2, 3, 4));
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, shader, "MyColor", new Vector4(1, 2, 3, 4), new Vector4(1, 2, 3, 4));

        instance.Set("MyColor", new Vector4(5, 6, 7, 8));
        AssertInstancesHaveValues(GraphRoot.TextureFX, effect, shader, "MyColor", new Vector4(5, 6, 7, 8), new Vector4(5, 6, 7, 8));
    }

    /// <summary>
    /// The compiled effect reads one variable per instance, each one with the path of its instance in the graph. The instances are the elements of
    /// the statements of the graph in the order of their creation, so their variables come in the order of their keys.
    /// </summary>
    static void AssertInstancesHaveValues(GraphRoot root, EffectInstance effect, string shader, string variable, object valueOfA, object valueOfB)
    {
        var variables = StrideHarness.GetCompiledVariables(effect, shader, variable).OrderBy(v => v.Key, StringComparer.Ordinal).ToList();
        var description = $"{root}: {string.Join("; ", variables.Select(v => $"{v.Key} = {v.Value}"))}";
        Assert.That(variables, Has.Count.EqualTo(2), description);
        Assert.Multiple(() =>
        {
            Assert.That(variables[0].Value, Is.EqualTo(valueOfA), $"first instance: {variables[0].Key} ({description})");
            Assert.That(variables[1].Value, Is.EqualTo(valueOfB), $"second instance: {variables[1].Key} ({description})");
        });
    }
}
