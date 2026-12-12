using NUnit.Framework;
using Stride.Core;
using Stride.Games;
using Stride.Graphics;
using Stride.Rendering;
using VL.Stride.Rendering;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The parts of <see cref="VLForwardRenderer"/> that can be checked without a game, ported from Stride's tests of its ForwardRenderer.
/// </summary>
[TestFixture]
public class VLForwardRendererTests : StrideTestFixture
{
    RenderDrawContext drawContext = null!;
    GameTime previousTime = null!;

    [SetUp]
    public void CreateDrawContext()
    {
        var services = StrideHarness.Services;
        var renderContext = RenderContext.GetShared(services);
        previousTime = renderContext.Time;
        renderContext.Time = new GameTime();
        drawContext = new RenderDrawContext(services, renderContext, services.GetSafeServiceAs<GraphicsContext>());
    }

    [TearDown]
    public void RestoreTime() => drawContext.RenderContext.Time = previousTime;

    /// <summary>
    /// The renderer binds only as many render targets as the transparent stage declares it outputs, dropping surplus opaque MRT targets
    /// such as those Local Reflections adds. Stride's ForwardRendererTransparentTargetsTest, see stride3d/stride#3251.
    /// </summary>
    [Test]
    public void TheTransparentStageBindsOnlyTheTargetsItDeclares()
    {
        var device = StrideHarness.GraphicsDevice;
        var commandList = drawContext.CommandList;

        var transparentStage = new RenderStage("Transparent", "Main")
        {
            Output = new RenderOutputDescription(PixelFormat.R8G8B8A8_UNorm, PixelFormat.D24_UNorm_S8_UInt),
        };
        var forwardRenderer = new VLForwardRenderer { TransparentRenderStage = transparentStage };

        // Only the target count matters
        var color = StrideHarness.Own(Texture.New2D(device, 16, 16, PixelFormat.R8G8B8A8_UNorm, TextureFlags.RenderTarget));
        var normal = StrideHarness.Own(Texture.New2D(device, 16, 16, PixelFormat.R8G8B8A8_UNorm, TextureFlags.RenderTarget));
        var specular = StrideHarness.Own(Texture.New2D(device, 16, 16, PixelFormat.R8G8B8A8_UNorm, TextureFlags.RenderTarget));
        var depth = StrideHarness.Own(Texture.New2D(device, 16, 16, PixelFormat.D24_UNorm_S8_UInt, TextureFlags.DepthStencil));

        using (drawContext.PushRenderTargetsAndRestore())
        {
            // The opaque stage left 3 color targets and the depth bound, as Local Reflections does
            commandList.SetRenderTargets(depth, color, normal, specular);
            Assert.That(commandList.RenderTargetCount, Is.EqualTo(3));

            forwardRenderer.SetTransparentStageRenderTargets(drawContext);

            Assert.That(commandList.RenderTargetCount, Is.EqualTo(1));
            Assert.That(commandList.RenderTargets[0], Is.SameAs(color));
            Assert.That(commandList.DepthStencilBuffer, Is.SameAs(depth));

            // Already the declared count: no change
            forwardRenderer.SetTransparentStageRenderTargets(drawContext);
            Assert.That(commandList.RenderTargetCount, Is.EqualTo(1));
        }
    }
}
