#nullable enable

using System;
using SkiaSharp;

namespace VL.Skia
{
    public static class OffscreenRendering
    {
        /// <summary>
        /// Renders into an image instead of a window, as a renderer renders a frame: with the same kind of <see cref="CallerInfo"/>, on the
        /// render context of the renderer, so that images on the GPU are drawn as well. Call it on the thread of the render context.
        /// </summary>
        /// <param name="renderContextProvider">The render context of the renderer; null renders on the CPU.</param>
        /// <param name="width">The width of the image in pixels.</param>
        /// <param name="height">The height of the image in pixels.</param>
        /// <param name="scaling">Pixels per DIP, as the renderer has it.</param>
        /// <param name="render">Draws the frame.</param>
        /// <returns>A raster image the caller disposes; null when the size is empty.</returns>
        public static SKImage? RenderToImage(this RenderContextProvider? renderContextProvider, int width, int height, float scaling, Action<CallerInfo> render)
        {
            if (width <= 0 || height <= 0)
                return null;

            var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
            if (renderContextProvider is null)
            {
                using var rasterSurface = SKSurface.Create(info);
                Render(rasterSurface, context: null);
                return rasterSurface.Snapshot();
            }

            var renderContext = renderContextProvider.GetRenderContext();
            using var _ = renderContext.MakeCurrent(forRendering: true);
            using var surface = SKSurface.Create(renderContext.SkiaContext, budgeted: false, info);
            if (surface is null)
                return null;
            Render(surface, renderContext.SkiaContext);
            using var image = surface.Snapshot();
            return image.ToRasterImage(ensurePixelData: true);

            void Render(SKSurface target, GRContext? context)
            {
                using (new SKAutoCanvasRestore(target.Canvas, true))
                    render(CallerInfo.InRenderer(width, height, target, context!, scaling));
                target.Flush();
            }
        }
    }
}
