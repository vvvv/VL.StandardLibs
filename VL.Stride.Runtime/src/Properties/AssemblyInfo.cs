global using VL.Core.Import;
global using Microsoft.Extensions.Logging;
using VL.Stride.Textures;
using VL.Stride;
using VL.Stride.Rendering;
using VL.Stride.Graphics;
using VL.Stride.Rendering.ComputeEffect;

[assembly: IncludeForeign]
[assembly: ImportType(typeof(TextureToSkImage), NamespacePrefixToStrip = "VL")]
[assembly: ImportNamespace("VL.Stride.Rendering.PostFX", Category = "Stride.Rendering.PostFX")]
[assembly: ImportType(typeof(SkiaRenderer))]
[assembly: ImportType(typeof(ModelReader))]
[assembly: ImportType(typeof(FromNativeTexture))]
[assembly: ImportType(typeof(FromSharedHandle))]
[assembly: ImportType(typeof(DirectComputeEffectDispatcher))]
[assembly: ImportType(typeof(CustomComputeEffectDispatcher))]