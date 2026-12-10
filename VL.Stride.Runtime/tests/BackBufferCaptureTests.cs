using NUnit.Framework;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Graphics;
using VL.Stride.Games;

namespace VL.Stride.Runtime.Tests;

/// <summary>The screenshot of a Stride window for vvvv's automation mode, from its back buffer (<see cref="GameWindowRenderer.ToPng"/>).</summary>
public class BackBufferCaptureTests
{
    // A PNG of Stride has 8 bits per channel: a float back buffer holds linear values, which are encoded to sRGB (0.5 is 188); a 10-bit one
    // (HDR10, or SDR in 10 bits) holds them encoded already, which stay (0.5 is 128)
    [TestCase(PixelFormat.R8G8B8A8_UNorm, 128)]
    [TestCase(PixelFormat.B8G8R8A8_UNorm, 128)]
    [TestCase(PixelFormat.R10G10B10A2_UNorm, 128)]
    [TestCase(PixelFormat.R16G16B16A16_Float, 188)]
    public void ABackBufferIsAPngOfEightBitsPerChannel(PixelFormat format, int gray)
    {
        var context = StrideHarness.Services.GetSafeServiceAs<GraphicsContext>();
        using var backBuffer = Texture.New2D(StrideHarness.GraphicsDevice, 4, 4, format, TextureFlags.RenderTarget | TextureFlags.ShaderResource);
        context.CommandList.Clear(backBuffer, new Color4(0.5f, 0.5f, 0.5f, 1));

        var png = GameWindowRenderer.ToPng(context, backBuffer);

        using var image = Image.Load(new MemoryStream(png));
        Assert.That(image.Description.Width, Is.EqualTo(4));
        var pixel = image.PixelBuffer[0].GetPixel<Color>(1, 1);
        Assert.That(new[] { pixel.R, pixel.G, pixel.B }, Is.All.InRange(gray - 2, gray + 2));
    }
}
