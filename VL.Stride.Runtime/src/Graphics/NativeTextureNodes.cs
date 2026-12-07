#nullable enable
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using Stride.Engine;
using Stride.Graphics;
using VL.Core;
using VL.Lib.Basics.Video;

namespace VL.Stride.Graphics;

/// <summary>
/// A Stride texture for a native Direct3D 11 texture (<c>ID3D11Texture2D*</c>) of the graphics device. The texture holds a reference of its own:
/// the native texture stays owned by the caller.
/// </summary>
[ProcessNode(Category = "Stride.Graphics.Texture.Advanced")]
public sealed unsafe class FromNativeTexture : IDisposable
{
    private readonly IGraphicsDeviceService graphicsDeviceService;
    private nint nativeTexture;
    private Texture? texture;

    public FromNativeTexture(NodeContext nodeContext)
    {
        graphicsDeviceService = nodeContext.AppHost.Services.GetRequiredService<Game>().GraphicsDeviceManager;
    }

    /// <param name="nativeTexture">The <c>ID3D11Texture2D*</c>.</param>
    /// <param name="output">The texture, null if the native texture is null or the graphics device doesn't use Direct3D 11.</param>
    public void Update(nint nativeTexture, out Texture? output)
    {
        if (nativeTexture != this.nativeTexture)
        {
            this.nativeTexture = nativeTexture;
            texture?.Dispose();
            texture = Create(nativeTexture);
        }
        output = texture;
    }

    private Texture? Create(nint nativeTexture)
    {
        var device = graphicsDeviceService.GraphicsDevice;
        if (nativeTexture == 0 || device.GetGraphicsDeviceType() != GraphicsDeviceType.Direct3D11)
            return null;

        return GraphicsMarshal.CreateTextureFromNative(device, (ID3D11Texture2D*)nativeTexture, takeOwnership: false);
    }

    public void Dispose() => texture?.Dispose();
}

/// <summary>
/// A Stride texture for a Direct3D 11 texture shared by another device or process, for example with Spout.
/// </summary>
[ProcessNode(Category = "Stride.Graphics.Texture.Advanced")]
public sealed unsafe class FromSharedHandle : IDisposable
{
    private readonly IGraphicsDeviceService graphicsDeviceService;
    private nint textureHandle;
    private Texture? texture;

    public FromSharedHandle(NodeContext nodeContext)
    {
        graphicsDeviceService = nodeContext.AppHost.Services.GetRequiredService<Game>().GraphicsDeviceManager;
    }

    /// <param name="textureHandle">The shared handle of the texture (<c>IDXGIResource::GetSharedHandle</c>).</param>
    /// <param name="output">The texture, null if the handle is null or can't be opened, or the graphics device doesn't use Direct3D 11.</param>
    public void Update(nint textureHandle, out Texture? output)
    {
        if (textureHandle != this.textureHandle)
        {
            this.textureHandle = textureHandle;
            texture?.Dispose();
            texture = Open(textureHandle);
        }
        output = texture;
    }

    private Texture? Open(nint textureHandle)
    {
        var device = graphicsDeviceService.GraphicsDevice;
        if (textureHandle == 0 || !device.TryGetNativeDevicePointer(GraphicsDeviceType.Direct3D11, out var nativeDevice))
            return null;

        ID3D11Texture2D* nativeTexture = null;
        var textureInterface = ID3D11Texture2D.Guid;
        HResult result = ((ID3D11Device*)nativeDevice)->OpenSharedResource((void*)textureHandle, &textureInterface, (void**)&nativeTexture);
        if (result.IsFailure)
            return null;

        // The opened texture is ours, the Stride texture takes over its reference
        return GraphicsMarshal.CreateTextureFromNative(device, nativeTexture, takeOwnership: true);
    }

    public void Dispose() => texture?.Dispose();
}
