using System.Reflection;
using NUnit.Framework;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Images;
using VL.Core;
using VL.Lib.Basics.Resources;
using VL.Stride.Rendering.PostFX;
using VL.Stride.Shaders.ShaderFX;
using VL.Stride.Shaders.ShaderFX.Control;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The CustomColorTransform node: a ShaderFX graph inside Stride's color transform group, through the real path (group effect compiled,
/// the group copies the parameters of the transforms into its own collection).
/// </summary>
[TestFixture]
public class ColorTransformTests : StrideTestFixture
{
    [SetUp]
    public void SetUp()
    {
        // What the node asks the app host for
        if (AppHost.Current.Services.GetDeviceProvider() is null)
            AppHost.Current.Services.RegisterService<IResourceProvider<GraphicsDevice>>(ResourceProvider.Return(StrideHarness.GraphicsDevice));
    }

    /// <summary>A color transform group with the transforms of CustomColorTransform nodes, driven the way the group does it when it draws.</summary>
    sealed class TransformGroup
    {
        static readonly MethodInfo collectTransformsParameters = typeof(ColorTransformGroup).GetMethod("CollectTransformsParameters", BindingFlags.Instance | BindingFlags.NonPublic)!;
        static readonly FieldInfo transformGroupEffect = typeof(ColorTransformGroup).GetField("transformGroupEffect", BindingFlags.Instance | BindingFlags.NonPublic)!;

        readonly ColorTransformGroup group = new();
        readonly RenderDrawContext drawContext;

        public TransformGroup()
        {
            var services = StrideHarness.Services;
            var renderContext = RenderContext.GetShared(services);
            group.Initialize(renderContext);
            drawContext = new RenderDrawContext(services, renderContext, services.GetService<GraphicsContext>());
        }

        public void Add(SetVar<Color4> output)
        {
            var node = StrideHarness.Own(new CustomColorTransformNode());
            group.Transforms.Add(node.Update(
                (out object state) => state = new object(),
                (object stateInput, SetVar<Color4> input, out object stateOutput, out SetVar<Color4> graph) => { stateOutput = stateInput; graph = output; })!);
        }

        /// <summary>Compiles the effect of the group if needed, prepares it and copies the parameters of the transforms.</summary>
        public void Collect() => collectTransformsParameters.Invoke(group, [drawContext]);

        /// <summary>What the group holds: the values of the transforms, copied.</summary>
        public ParameterCollection Parameters => group.Parameters;

        public EffectInstance EffectInstance => ((ImageEffectShader)transformGroupEffect.GetValue(group)!).EffectInstance;

        /// <summary>The parameters of the compiled effect of the group, whose layout says where the values are.</summary>
        public ParameterCollection EffectParameters => EffectInstance.Parameters;
    }

    /// <summary>
    /// The keys of the compiled group effect carry the path of the graph in the transform's effect (<c>.InputGraph</c>) and the position of the transform in the
    /// group (<c>.Transforms[i]</c>). Two transforms, each with its own instance and values; values changed after the first frame reach the group too and
    /// the transforms don't overwrite each other.
    /// </summary>
    [Test]
    public void UniformPinsOfTheGraphReachTheVariablesOfTheirTransform()
    {
        var shader = ShaderFXGraphs.ColorShader;
        var a = new ShaderFXInstance<Color4>(shader);
        var b = new ShaderFXInstance<Color4>(shader);
        var group = new TransformGroup();
        group.Add(a.Output);
        group.Add(b.Output);

        group.Collect();
        Assert.That(group.EffectInstance.Effect, Is.Not.Null);

        void AssertGroupHasValues(string variable, object valueOfA, object valueOfB)
        {
            group.Collect();
            var keys = group.EffectParameters.Layout.LayoutParameterKeyInfos.Select(i => i.Key)
                .Where(k => k.Name.StartsWith(shader + "." + variable + ".", StringComparison.Ordinal)).OrderBy(k => k.Name, StringComparer.Ordinal).ToList();
            var description = string.Join("; ", keys.Select(k => k.Name));
            Assert.That(keys, Has.Count.EqualTo(2), description);
            Assert.Multiple(() =>
            {
                foreach (var (suffix, expected) in new[] { (".Transforms[0]", valueOfA), (".Transforms[1]", valueOfB) })
                {
                    var key = keys.Single(k => k.Name.EndsWith(suffix, StringComparison.Ordinal));
                    Assert.That(StrideHarness.GetValue(group.Parameters, key), Is.EqualTo(expected), key.Name);
                }
            });
        }

        a.Set("MyColor", new Vector4(1, 2, 3, 4));
        b.Set("MyColor", new Vector4(5, 6, 7, 8));
        a.Set("MyInt", 10);
        b.Set("MyInt", 20);
        AssertGroupHasValues("MyColor", new Vector4(1, 2, 3, 4), new Vector4(5, 6, 7, 8));
        AssertGroupHasValues("MyInt", 10, 20);

        a.Set("MyColor", new Vector4(9, 9, 9, 9));
        b.Set("MyInt", 30);
        AssertGroupHasValues("MyColor", new Vector4(9, 9, 9, 9), new Vector4(5, 6, 7, 8));
        AssertGroupHasValues("MyInt", 10, 30);
    }

    /// <summary>
    /// A transform added after the first frame changes the layout of the group's effect: the values of both transforms arrive at the keys of the new layout.
    /// </summary>
    [Test]
    public void ATransformAddedAfterTheFirstFrameGetsItsValuesAndKeepsTheOthers()
    {
        var shader = ShaderFXGraphs.ColorShader;
        var a = new ShaderFXInstance<Color4>(shader);
        var b = new ShaderFXInstance<Color4>(shader);
        var group = new TransformGroup();
        group.Add(a.Output);

        a.Set("MyColor", new Vector4(1, 2, 3, 4));
        group.Collect();

        group.Add(b.Output);
        b.Set("MyColor", new Vector4(5, 6, 7, 8));
        group.Collect();

        Vector4 Read(int index) => group.Parameters.Get(group.EffectParameters.Layout.LayoutParameterKeyInfos
            .Select(i => i.Key).OfType<ValueParameterKey<Vector4>>()
            .Single(k => k.Name == $"{shader}.MyColor.Value.Computes[0].Before.InputGraph.Transforms[{index}]"));
        Assert.That(Read(0), Is.EqualTo(new Vector4(1, 2, 3, 4)));
        Assert.That(Read(1), Is.EqualTo(new Vector4(5, 6, 7, 8)));
    }

    /// <summary>
    /// Resources are copied by their binding slots: two transforms, each with its own texture and sampler.
    /// </summary>
    [Test]
    public void TextureAndSamplerUniformPinsOfTheGraphReachTheVariablesOfTheirTransform()
    {
        var shader = "ShaderFXColorTexture_Plain_ShaderFX";
        var a = new ShaderFXInstance<Color4>(shader);
        var b = new ShaderFXInstance<Color4>(shader);
        var device = StrideHarness.GraphicsDevice;
        using var textureA = Texture.New2D(device, 4, 4, PixelFormat.R8G8B8A8_UNorm, TextureFlags.ShaderResource);
        using var textureB = Texture.New2D(device, 4, 4, PixelFormat.R8G8B8A8_UNorm, TextureFlags.ShaderResource);
        var samplerDescriptionA = new SamplerStateDescription(TextureFilter.Point, TextureAddressMode.Clamp);
        var samplerDescriptionB = new SamplerStateDescription(TextureFilter.Linear, TextureAddressMode.Wrap);
        using var samplerA = SamplerState.New(device, in samplerDescriptionA);
        using var samplerB = SamplerState.New(device, in samplerDescriptionB);

        // The second transform adds the color it gets: the shader compiler drops the first transform (and its resources) if the second ignores its input
        var sourceColor = ShaderFXUtils.Semantic<Color4>("SOURCECOLOR", "SourceColor");
        var second = ShaderFXUtils.DeclAndSetVar("SecondTransform", new BinaryOperation<Color4>("Plus", b.Output.GetVarValue(), sourceColor.GetVarValue()));
        var group = new TransformGroup();
        group.Add(a.Output);
        group.Add(second);

        void AssertGroupHasObjects(string variable, object valueOfA, object valueOfB)
        {
            group.Collect();
            // The slots of the layout, the same ones the effect binds its resources from
            var infos = group.EffectParameters.Layout.LayoutParameterKeyInfos
                .Where(i => i.Key.Name.StartsWith(shader + "." + variable + ".", StringComparison.Ordinal)).ToList();
            Assert.That(infos, Has.Count.EqualTo(2), string.Join("; ", infos.Select(i => i.Key.Name)));
            Assert.That(group.Parameters.ObjectValues[infos.Single(i => i.Key.Name.EndsWith(".Transforms[0]")).BindingSlot], Is.SameAs(valueOfA));
            Assert.That(group.Parameters.ObjectValues[infos.Single(i => i.Key.Name.EndsWith(".Transforms[1]")).BindingSlot], Is.SameAs(valueOfB));
        }

        a.Set("MyTexture", textureA);
        b.Set("MyTexture", textureB);
        a.Set("MySampler", samplerA);
        b.Set("MySampler", samplerB);
        group.Collect();
        AssertGroupHasObjects("MyTexture", textureA, textureB);
        AssertGroupHasObjects("MySampler", samplerA, samplerB);

        a.Set("MyTexture", textureB);
        AssertGroupHasObjects("MyTexture", textureB, textureB);
    }

    /// <summary>
    /// A stage variable is one variable for all instances, its key has no composition path and so no ".Transforms[i]" either.
    /// </summary>
    [Test]
    public void StageUniformPinsOfTheGraphReachTheOneVariable()
    {
        var shader = "ShaderFXColor_Stage_ShaderFX";
        var a = new ShaderFXInstance<Color4>(shader);
        var group = new TransformGroup();
        group.Add(a.Output);
        group.Collect();

        foreach (var value in new[] { new Vector4(1, 2, 3, 4), new Vector4(5, 6, 7, 8) })
        {
            a.Set("MyColor", value);
            group.Collect();
            var keys = group.EffectParameters.Layout.LayoutParameterKeyInfos.Select(i => i.Key).Where(k => k.Name.StartsWith(shader + ".MyColor")).ToList();
            Assert.That(keys.Select(k => k.Name), Is.EqualTo(new[] { shader + ".MyColor" }));
            Assert.That(group.Parameters.Get((ValueParameterKey<Vector4>)keys[0]), Is.EqualTo(value));
        }
    }
}
