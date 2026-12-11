using NUnit.Framework;
using Stride.Core;
using Stride.Rendering.ComputeEffect;
using Stride.Core.Mathematics;
using Stride.Games;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Shaders;
using VL.Stride.Rendering;
using VL.Stride.Rendering.ComputeEffect;
using VL.Stride.Shaders.ShaderFX;
using VL.Stride.Shaders.ShaderFX.Control;
using Buffer = Stride.Graphics.Buffer;
using ComputeShaderBaseKeys = Stride.Rendering.ComputeEffect.ComputeShaderBaseKeys;
using ServiceRegistry = Stride.Core.ServiceRegistry;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// ShaderFX nodes outside of materials, drawn (or dispatched) the way their graph roots are used and read back: a uniform in <c>cbuffer PerMaterial</c> or a
/// texture in <c>rgroup PerMaterial</c> next to the same with plain uniforms. Pixels come from <see cref="ShaderGraph.ComposeShader"/> (TextureFX),
/// the composition pins of an effect node, <see cref="ShaderGraph.ComposeDrawShader"/> and <see cref="ShaderGraph.ComposeComputeShader"/> (a buffer).
/// </summary>
[TestFixture]
public class RootRenderTests : StrideTestFixture
{
    const int Size = 4;
    static readonly Vector4 ValueA = new(0.25f, 0.5f, 0.75f, 1);
    static readonly Vector4 ValueB = new(0.75f, 0.5f, 0.25f, 1);

    RenderContext renderContext = null!;
    GameTime previousTime = null!;
    RenderDrawContext drawContext = null!;
    Texture target = null!;

    [SetUp]
    public void SetUp()
    {
        var services = StrideHarness.Services;
        renderContext = RenderContext.GetShared(services);
        previousTime = renderContext.Time;
        renderContext.Time = new GameTime();
        drawContext = new RenderDrawContext(services, renderContext, services.GetSafeServiceAs<GraphicsContext>());
        target = StrideHarness.Own(Texture.New2D(StrideHarness.GraphicsDevice, Size, Size, PixelFormat.R32G32B32A32_Float, TextureFlags.RenderTarget | TextureFlags.ShaderResource));
    }

    [TearDown]
    public void TearDown() => renderContext.Time = previousTime;

    static string Plain(bool perMaterial) => perMaterial ? "ShaderFXFloat4_PerMaterial_ShaderFX" : "ShaderFXFloat4_Plain_ShaderFX";
    static string PlainColor(bool perMaterial) => perMaterial ? "ShaderFXColor_PerMaterial_ShaderFX" : "ShaderFXColor_Plain_ShaderFX";

    Vector4 ReadCenter()
    {
        drawContext.ResourceGroupAllocator.Flush();
        var pixels = target.GetData<Vector4>(drawContext.CommandList);
        return pixels[(Size / 2) * Size + Size / 2];
    }

    /// <summary>The way the TextureFX nodes draw: output texture set, then <c>Draw</c> of the effect.</summary>
    Vector4 Draw(TextureFXEffect effect)
    {
        effect.SetOutput(target);
        effect.Draw(drawContext);
        return ReadCenter();
    }

    [Test]
    public void TextureFXGraph_Uniform([Values] bool perMaterial)
    {
        var node = new ShaderFXInstance<Vector4>(Plain(perMaterial));
        var effect = StrideHarness.Own(ShaderGraph.ComposeShader(StrideHarness.GraphicsDevice, new Do<Vector4>(ShaderGraph.BuildFinalShaderGraph(node.Output.GetVarValue()), node.Output.GetVarValue())));
        effect.Initialize(RenderContext.GetShared(StrideHarness.Services));

        node.Set("MyColor", ValueA);
        RenderHarness.AssertPixel(Draw(effect), ValueA, "first value");
        node.Set("MyColor", ValueB);
        RenderHarness.AssertPixel(Draw(effect), ValueB, "changed value");
    }

    /// <summary>
    /// An input with a key, like the WorldViewProjection node of ShaderFX, reads the value the parameters hold under that key. The matrix is
    /// symmetric, so its first row is the same whether the shader reads it transposed or not.
    /// </summary>
    [Test]
    public void TextureFXGraph_InputOfAKey()
    {
        var input = new InputValue<Matrix>(TransformationKeys.WorldViewProjection);
        var firstRow = new Transform<Matrix, Vector4>("Transform", ShaderFXUtils.Constant(new Vector4(1, 0, 0, 0)).GetVarValue(), input);
        var effect = StrideHarness.Own(ShaderGraph.ComposeShader(StrideHarness.GraphicsDevice, new Do<Vector4>(ShaderGraph.BuildFinalShaderGraph(firstRow), firstRow)));
        effect.Initialize(RenderContext.GetShared(StrideHarness.Services));

        effect.Parameters.Set(TransformationKeys.WorldViewProjection, new Matrix(
            ValueA.X, ValueA.Y, ValueA.Z, ValueA.W,
            ValueA.Y, 1, 0, 0,
            ValueA.Z, 0, 1, 0,
            ValueA.W, 0, 0, 1));
        RenderHarness.AssertPixel(Draw(effect), ValueA, "first row of the matrix");
    }

    /// <summary>The same for a vector key.</summary>
    [Test]
    public void TextureFXGraph_InputOfAVectorKey()
    {
        var input = new InputValue<Vector4>(TransformationKeys.Eye);
        var effect = StrideHarness.Own(ShaderGraph.ComposeShader(StrideHarness.GraphicsDevice, new Do<Vector4>(ShaderGraph.BuildFinalShaderGraph(input), input)));
        effect.Initialize(RenderContext.GetShared(StrideHarness.Services));

        effect.Parameters.Set(TransformationKeys.Eye, ValueB);
        RenderHarness.AssertPixel(Draw(effect), ValueB, "the vector of the key");
    }

    [Test]
    public void TextureFXGraph_Texture([Values] bool rgroup)
    {
        var shader = rgroup ? "ShaderFXFloat4Texture_RGroup_ShaderFX" : "ShaderFXFloat4Texture_Plain_ShaderFX";
        var node = new ShaderFXInstance<Vector4>(shader);
        var device = StrideHarness.GraphicsDevice;
        using var red = Texture.New2D(device, 1, 1, PixelFormat.R8G8B8A8_UNorm, new[] { new Color(255, 0, 0, 255) });
        using var green = Texture.New2D(device, 1, 1, PixelFormat.R8G8B8A8_UNorm, new[] { new Color(0, 255, 0, 255) });
        var effect = StrideHarness.Own(ShaderGraph.ComposeShader(device, new Do<Vector4>(ShaderGraph.BuildFinalShaderGraph(node.Output.GetVarValue()), node.Output.GetVarValue())));
        effect.Initialize(RenderContext.GetShared(StrideHarness.Services));

        node.Set("MyTexture", red);
        node.Set("MySampler", device.SamplerStates.PointClamp);
        RenderHarness.AssertPixel(Draw(effect), new Vector4(1, 0, 0, 1), "red texture");
        node.Set("MyTexture", green);
        RenderHarness.AssertPixel(Draw(effect), new Vector4(0, 1, 0, 1), "changed texture");
    }

    [Test]
    public void CompositionPinsOfATextureFXNode_Uniform([Values] bool perMaterial)
    {
        var effect = ShaderFXGraphs.ComposeEffectNodeEffect(Plain(perMaterial), out var a, out var b);
        a.Set("MyColor", new Vector4(0.25f, 0.5f, 0, 0));
        b.Set("MyColor", new Vector4(0.5f, 0.25f, 0.5f, 1));
        RenderHarness.AssertPixel(Draw(effect), new Vector4(0.75f, 0.75f, 0.5f, 1), "sum of both instances");
        a.Set("MyColor", new Vector4(0.5f, 0, 0.25f, 0));
        RenderHarness.AssertPixel(Draw(effect), new Vector4(1, 0.25f, 0.75f, 1), "a changed");
    }

    /// <summary>The way an effect is drawn without a mesh: pipeline state with the effect, <c>Apply</c>, one triangle covering the target.</summary>
    [Test]
    public void DrawGraph_Uniform([Values] bool perMaterial)
    {
        var device = StrideHarness.GraphicsDevice;
        var vertex = new ShaderFXInstance<Vector4>("ShaderFXFullscreenVertex_ShaderFX");
        var pixel = new ShaderFXInstance<Color4>(PlainColor(perMaterial));
        var pixelValue = pixel.Output.GetVarValue();
        var effect = StrideHarness.Own(ShaderGraph.ComposeDrawShader(device,
            new Do<Vector4>(ShaderGraph.BuildFinalShaderGraph(vertex.Output.GetVarValue()), vertex.Output.GetVarValue()),
            new Do<Color4>(ShaderGraph.BuildFinalShaderGraph(pixelValue), pixelValue)));
        effect.Initialize(StrideHarness.Services);

        pixel.Set("MyColor", ValueA);
        RenderHarness.AssertPixel(DrawFullscreen(effect), ValueA, "first value");
        pixel.Set("MyColor", ValueB);
        RenderHarness.AssertPixel(DrawFullscreen(effect), ValueB, "changed value");
    }

    Vector4 DrawFullscreen(DynamicEffectInstance effect)
    {
        var commandList = drawContext.CommandList;
        effect.UpdateEffect(StrideHarness.GraphicsDevice);
        var pipelineState = new MutablePipelineState(StrideHarness.GraphicsDevice);
        pipelineState.State.SetDefaults();
        pipelineState.State.RootSignature = effect.RootSignature;
        pipelineState.State.EffectBytecode = effect.Effect.Bytecode;
        pipelineState.State.PrimitiveType = PrimitiveType.TriangleList;
        pipelineState.State.RasterizerState = RasterizerStateDescription.Default;
        pipelineState.State.RasterizerState.CullMode = CullMode.None;
        pipelineState.State.Output.RenderTargetCount = 1;
        pipelineState.State.Output.RenderTargetFormat0 = target.Format;
        pipelineState.Update();

        using (drawContext.PushRenderTargetsAndRestore())
        {
            commandList.SetRenderTargetAndViewport(null, target);
            commandList.Clear(target, Color4.Black);
            commandList.SetPipelineState(pipelineState.CurrentState);
            effect.Apply(drawContext.GraphicsContext);
            commandList.Draw(3);
        }
        return ReadCenter();
    }

    /// <summary>Dispatched by a dispatcher of the test (the production ones need a node context): one thread group, the buffer is read back.</summary>
    [Test]
    public void ComputeGraph_Uniform([Values] bool perMaterial)
    {
        var device = StrideHarness.GraphicsDevice;
        var node = new ShaderFXInstance<Vector4>(Plain(perMaterial));
        var buffer = StrideHarness.Own(Buffer.Structured.New<Vector4>(device, 1, unorderedAccess: true));
        var setItem = new SetItemRWBuffer<Vector4>(new DeclBuffer { Resource = buffer }, node.Output.GetVarValue(), new ComputeValue<uint>());
        var effect = StrideHarness.Own(ShaderGraph.ComposeComputeShader(device, StrideHarness.Services, ShaderGraph.BuildFinalShaderGraph(setItem)));
        effect.ThreadGroupSize = Int3.One; // the node sets it from its pin
        effect.Dispatcher = new SingleGroupDispatcher();
        // like the scheduler of the app, which draws with a default view
        using var _ = RenderContext.GetShared(StrideHarness.Services).PushRenderViewAndRestore(new RenderView { NearClipPlane = 0.05f, FarClipPlane = 1000 });

        node.Set("MyColor", ValueA);
        effect.Draw(drawContext);
        Assert.That(effect.LastError, Is.Null.Or.Empty);
        RenderHarness.AssertPixel(buffer.GetData<Vector4>(drawContext.CommandList)[0], ValueA, "first value");
        node.Set("MyColor", ValueB);
        effect.Draw(drawContext);
        RenderHarness.AssertPixel(buffer.GetData<Vector4>(drawContext.CommandList)[0], ValueB, "changed value");
    }

    sealed class SingleGroupDispatcher : IComputeEffectDispatcher
    {
        public void UpdateParameters(ParameterCollection parameters, Int3 threadGroupSize) => parameters.Set(ComputeShaderBaseKeys.ThreadGroupCountGlobal, Int3.One);
        public void Dispatch(RenderDrawContext context) => context.CommandList.Dispatch(1, 1, 1);
    }
}
