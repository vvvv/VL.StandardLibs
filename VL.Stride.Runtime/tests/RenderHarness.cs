using NUnit.Framework;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Compositing;
using Stride.Rendering.Materials;
using VL.Stride.Rendering;
using Buffer = Stride.Graphics.Buffer;
using MeshRenderFeature = VL.Stride.Rendering.MeshRenderFeature;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// Draws meshes with materials through Stride's mesh pipeline into a small render target, without a game or a window, and reads the pixels back.
/// The render features are the ones of <c>DefaultRenderSetup</c> in VL.Stride.Engine.vl which matter for a material: vvvv's <see cref="MeshRenderFeature"/> with
/// <see cref="TransformRenderFeature"/>, <see cref="MaterialRenderFeature"/> and <see cref="VLEffectRenderFeature"/>, the stage selector for
/// <see cref="MaterialHarness.ModelEffect"/> and the <see cref="MeshPipelineProcessor"/>. Lights, shadows and skinning are left out.
/// The stages are driven like <c>GraphicsCompositor.DrawCore</c> and <c>ForwardRenderer</c> do it: collect, extract, prepare (which prepares the
/// effect permutations and the resource groups), draw the render stages of the view, flush, reset.
/// </summary>
sealed class RenderHarness : IDisposable
{
    public const int Size = 4;

    readonly RenderSystem renderSystem = new();
    readonly VisibilityGroup visibilityGroup;
    readonly RenderContext renderContext;
    readonly RenderDrawContext drawContext;
    readonly GraphicsContext graphicsContext;
    readonly RenderStage opaqueStage;
    readonly RenderStage transparentStage;
    readonly RenderOutputDescription previousRenderOutput;
    readonly GameTime previousTime;
    readonly RenderSystem previousRenderSystem;
    readonly VisibilityGroup previousVisibilityGroup;
    readonly Texture colorTarget;
    readonly Texture depthTarget;
    readonly MeshDraw quad;

    public RenderHarness()
    {
        var services = StrideHarness.Services;
        var device = StrideHarness.GraphicsDevice;
        renderContext = RenderContext.GetShared(services);
        graphicsContext = services.GetSafeServiceAs<GraphicsContext>();
        drawContext = new RenderDrawContext(services, renderContext, graphicsContext);

        // The same float format as the forward renderer uses for linear rendering, so that the pixels are exact
        colorTarget = Texture.New2D(device, Size, Size, PixelFormat.R32G32B32A32_Float, TextureFlags.RenderTarget | TextureFlags.ShaderResource);
        depthTarget = Texture.New2D(device, Size, Size, PixelFormat.D32_Float, TextureFlags.DepthStencil);

        opaqueStage = new RenderStage("Opaque", "Main") { SortMode = new StateChangeSortMode() };
        transparentStage = new RenderStage("Transparent", "Main") { SortMode = new BackToFrontSortMode() };
        previousRenderOutput = renderContext.RenderOutput;
        previousTime = renderContext.Time;
        previousRenderSystem = renderContext.RenderSystem;
        previousVisibilityGroup = renderContext.VisibilityGroup;
        renderContext.RenderOutput = new RenderOutputDescription(colorTarget.Format, depthTarget.Format);
        opaqueStage.OutputValidator.Validate(ref renderContext.RenderOutput);
        transparentStage.OutputValidator.Validate(ref renderContext.RenderOutput);
        renderSystem.RenderStages.Add(opaqueStage);
        renderSystem.RenderStages.Add(transparentStage);

        var meshFeature = new MeshRenderFeature
        {
            RenderFeatures =
            {
                new TransformRenderFeature(),
                new MaterialRenderFeature(),
                new VLEffectRenderFeature(),
            },
            RenderStageSelectors =
            {
                new MeshTransparentRenderStageSelector
                {
                    EffectName = MaterialHarness.ModelEffect,
                    RenderGroup = RenderGroupMask.All,
                    OpaqueRenderStage = opaqueStage,
                    TransparentRenderStage = transparentStage,
                },
            },
            PipelineProcessors =
            {
                new MeshPipelineProcessor { TransparentRenderStage = transparentStage },
            },
        };
        renderSystem.RenderFeatures.Add(meshFeature);
        renderSystem.Initialize(renderContext);
        visibilityGroup = new VisibilityGroup(renderSystem);

        quad = CreateQuad(device);
    }

    /// <summary>
    /// A quad which covers the whole target when drawn with identity view and projection.
    /// </summary>
    static MeshDraw CreateQuad(GraphicsDevice device)
    {
        var vertices = new[]
        {
            new VertexPositionNormalTexture(new Vector3(-1, -1, 0.5f), Vector3.UnitZ, new Vector2(0, 1)),
            new VertexPositionNormalTexture(new Vector3(-1, 1, 0.5f), Vector3.UnitZ, new Vector2(0, 0)),
            new VertexPositionNormalTexture(new Vector3(1, 1, 0.5f), Vector3.UnitZ, new Vector2(1, 0)),
            new VertexPositionNormalTexture(new Vector3(1, -1, 0.5f), Vector3.UnitZ, new Vector2(1, 1)),
        };
        var indices = new[] { 0, 1, 2, 0, 2, 3 };
        return new MeshDraw
        {
            PrimitiveType = PrimitiveType.TriangleList,
            DrawCount = indices.Length,
            IndexBuffer = new IndexBufferBinding(Buffer.Index.New(device, indices), true, indices.Length),
            VertexBuffers = [new VertexBufferBinding(Buffer.Vertex.New(device, vertices), VertexPositionNormalTexture.Layout, vertices.Length)],
        };
    }

    /// <summary>
    /// Adds a quad which covers the target (or, scaled and moved along x, a part of it) and is drawn with the first pass of the material. Several quads side by side can be read one by one with <see cref="RenderAll"/> and <see cref="Pixel"/>.
    /// </summary>
    public RenderMesh AddQuad(Material material, float xCenter = 0, float xScale = 1)
    {
        var mesh = new Mesh { Draw = quad };
        var renderMesh = new RenderMesh
        {
            Mesh = mesh,
            ActiveMeshDraw = quad,
            MaterialPass = material.Passes[0],
            RenderGroup = RenderGroup.Group0,
            IsShadowCaster = false,
            World = Matrix.Scaling(xScale, 1, 1) * Matrix.Translation(xCenter, 0, 0),
            BoundingBox = new BoundingBoxExt(new BoundingBox(new Vector3(-1, -1, 0), new Vector3(1, 1, 1))),
            Source = this,
            RenderModel = new RenderModel(),
        };
        visibilityGroup.RenderObjects.Add(renderMesh);
        return renderMesh;
    }

    /// <summary>Asserts the color of a pixel. The alpha channel is left out where the shader under test adds to the color target, alpha included.</summary>
    public static void AssertPixel(Vector4 actual, Vector4 expected, string? message = null, bool compareAlpha = true)
    {
        Assert.That(actual.X, Is.EqualTo(expected.X).Within(0.01), message + " (R) " + actual);
        Assert.That(actual.Y, Is.EqualTo(expected.Y).Within(0.01), message + " (G) " + actual);
        Assert.That(actual.Z, Is.EqualTo(expected.Z).Within(0.01), message + " (B) " + actual);
        if (compareAlpha)
            Assert.That(actual.W, Is.EqualTo(expected.W).Within(0.01), message + " (A) " + actual);
    }

    /// <summary>
    /// Renders everything added so far and returns the center pixel of the target (the quads cover all of it).
    /// </summary>
    public Vector4 Render()
    {
        var pixels = RenderAll();
        return pixels[(Size / 2) * Size + Size / 2];
    }

    /// <summary>
    /// Renders everything added so far, one frame, and returns all pixels.
    /// </summary>
    public Vector4[] RenderAll()
    {
        var commandList = graphicsContext.CommandList;
        var view = new RenderView
        {
            View = Matrix.Identity,
            Projection = Matrix.Identity,
            ViewProjection = Matrix.Identity,
            NearClipPlane = 0,
            FarClipPlane = 1,
            ViewSize = new Vector2(Size, Size),
            CullingMode = CameraCullingMode.None,
        };
        renderContext.Time = new GameTime();

        using (renderContext.PushRenderViewAndRestore(view))
        using (renderDrawContext_PushRenderTargets())
        {
            renderContext.RenderSystem = renderSystem;
            renderSystem.Views.Add(view);
            view.RenderStages.Add(opaqueStage);
            view.RenderStages.Add(transparentStage);

            visibilityGroup.Reset();
            renderContext.VisibilityGroup = visibilityGroup;

            renderSystem.Collect(renderContext);
            visibilityGroup.TryCollect(view);
            renderSystem.Extract(renderContext);
            renderSystem.Prepare(drawContext);

            commandList.Clear(colorTarget, Color4.Black);
            commandList.Clear(depthTarget, DepthStencilClearOptions.DepthBuffer);
            commandList.SetRenderTargetAndViewport(depthTarget, colorTarget);

            renderSystem.Draw(drawContext, view, opaqueStage);
            renderSystem.Draw(drawContext, view, transparentStage);

            renderSystem.Flush(drawContext);
            renderSystem.Reset();
        }

        drawContext.ResourceGroupAllocator.Flush();
        return colorTarget.GetData<Vector4>(commandList);
    }

    /// <summary>The pixel of the column x in the middle row.</summary>
    public static Vector4 Pixel(Vector4[] pixels, int x) => pixels[(Size / 2) * Size + x];

    IDisposable renderDrawContext_PushRenderTargets() => drawContext.PushRenderTargetsAndRestore();

    public void Dispose()
    {
        renderSystem.Dispose();
        renderContext.RenderOutput = previousRenderOutput;
        renderContext.Time = previousTime;
        renderContext.RenderSystem = previousRenderSystem;
        renderContext.VisibilityGroup = previousVisibilityGroup;
        colorTarget.Dispose();
        depthTarget.Dispose();
        quad.IndexBuffer.Buffer.Dispose();
        quad.VertexBuffers[0].Buffer.Dispose();
    }
}
