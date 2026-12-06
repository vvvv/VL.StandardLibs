using Stride.Core.IO;
using Stride.Rendering;
using Stride.Shaders.Compiler;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reactive.Subjects;
using VL.Stride.Core.IO;
using VL.Stride.Utils;

namespace VL.Stride.Rendering
{
    static class EffectSystemExtensions
    {
        public static void InstallEffectCompilerWithCustomPaths(this EffectSystem effectSystem)
        {
            var databaseProvider = effectSystem.Services.GetService<IDatabaseFileProviderService>();
            var shaderFileProvider = new ShaderFileProvider(databaseProvider.FileProvider);
            effectSystem.Services.AddService(shaderFileProvider);
            effectSystem.Compiler = EffectCompilerFactory.CreateEffectCompiler(shaderFileProvider, effectSystem, database: databaseProvider.FileProvider);
        }

        public static void EnsurePathIsVisible(this EffectSystem effectSystem, string path)
        {
            var shaderFileProvider = effectSystem.Services.GetService<ShaderFileProvider>();
            if (shaderFileProvider != null && shaderFileProvider.Ensure(path))
            {
                lock (shaderFolderBecameVisible)
                    shaderFolderBecameVisible.OnNext(path);
            }
        }

        public static IVirtualFileProvider GetFileProviderForSpecificPath(this EffectSystem effectSystem, string path)
        {
            var shaderFileProvider = effectSystem.Services.GetService<ShaderFileProvider>();
            if (shaderFileProvider != null && shaderFileProvider.TryGetFileProvider(path, out var fileProvider))
                return fileProvider;
            return null;
        }

        /// <summary>
        /// The provider to read the shaders of a folder with: the files of the folder first, then everything the effect system sees.
        /// Without it a shader of the folder is read from whichever visible folder has a file of that name first.
        /// </summary>
        internal static IVirtualFileProvider GetFileProviderPreferring(this EffectSystem effectSystem, string path)
        {
            var own = path is null ? null : effectSystem.GetFileProviderForSpecificPath(path);
            if (own is null)
                return effectSystem.FileProvider;
            return new AggregateFileProvider(own, effectSystem.FileProvider);
        }

        /// <summary>
        /// The shader files of the given name in the visible folders, in the order the effect system looks into them:
        /// the first one is the one Stride loads the shader from.
        /// </summary>
        internal static IReadOnlyList<string> FindShaderFiles(this EffectSystem effectSystem, string shaderName)
        {
            var shaderFileProvider = effectSystem.Services.GetService<ShaderFileProvider>();
            return shaderFileProvider?.FindShaderFiles(shaderName + ".sdsl") ?? Array.Empty<string>();
        }

        /// <summary>
        /// Raises the path of a shaders folder when it becomes visible to the effect system (it never goes away again).
        /// Node descriptions of other folders subscribe to it to see whether they now collide with the new folder.
        /// </summary>
        internal static IObservable<string> ShaderFolderBecameVisible => shaderFolderBecameVisible;
        static readonly Subject<string> shaderFolderBecameVisible = new();

        /// <summary>Whether the shader file is in the shaders folder of the given path, to tell if a newly visible folder is of interest.</summary>
        internal static bool HasShaderFile(this EffectSystem effectSystem, string path, string shaderName)
        {
            var shaderFileProvider = effectSystem.Services.GetService<ShaderFileProvider>();
            return shaderFileProvider != null && shaderFileProvider.TryGetFileProvider(path, out var provider)
                && ((FlatFileSystemProvider)provider).TryGetFile(shaderName + ".sdsl", out _);
        }

        sealed class ShaderFileProvider : AggregateFileProvider
        {
            private readonly Dictionary<string, FileSystemProvider> fileProviders = new(StringComparer.OrdinalIgnoreCase);
            // The order the folders are looked into
            private readonly List<FlatFileSystemProvider> ordered = new();

            public ShaderFileProvider(params IVirtualFileProvider[] virtualFileProviders)
                : base(virtualFileProviders)
            {
            }

            /// <returns>True if the path was not visible before.</returns>
            public bool Ensure(string path)
            {
                lock (fileProviders)
                {
                    if (!fileProviders.TryGetValue(path, out var fileProvider))
                    {
                        var flat = new FlatFileSystemProvider(rootPath: null, path);
                        Add(flat);
                        fileProviders.Add(path, flat);
                        ordered.Add(flat);
                        return true;
                    }
                    return false;
                }
            }

            public IReadOnlyList<string> FindShaderFiles(string fileName)
            {
                lock (fileProviders)
                {
                    var result = new List<string>();
                    foreach (var provider in ordered)
                        if (provider.TryGetFile(fileName, out var file))
                            result.Add(file);
                    return result;
                }
            }

            public override bool FileExists(string url)
            {
                if (!base.FileExists(url))
                    return false;

                // Hide the source path recorded for a shader if it points outside the packages of the loaded bundles, see BundleSourcePaths
                if (url.EndsWith(BundleSourcePaths.UrlSuffix, StringComparison.Ordinal))
                {
                    using var reader = new StreamReader(OpenStream(url, VirtualFileMode.Open, VirtualFileAccess.Read));
                    return BundleSourcePaths.IsInsidePackageOfLoadedBundle(reader.ReadToEnd());
                }

                return true;
            }

            public bool TryGetFileProvider(string path, out FileSystemProvider fileProvider)
            {
                lock (fileProviders)
                {
                    return fileProviders.TryGetValue(path, out fileProvider);
                }
            }
        }

        // When Stride looks up shaders it assumes a flat folder structure (shaders/NAME.sdsl)
        // This class allows to organize the shaders in subfolders by keeping a mapping of name to file path in a local cache.
        sealed class FlatFileSystemProvider : FileSystemProvider
        {
            private Dictionary<string, string> filesFlat;
            private DateTime lastCheck;

            public FlatFileSystemProvider(string rootPath, string localBasePath) : base(rootPath, localBasePath)
            {
            }

            protected override string ConvertUrlToFullPath(string url)
            {
                var path = base.ConvertUrlToFullPath(url);
                if (url.StartsWith(EffectCompilerBase.DefaultSourceShaderFolder))
                {
                    var fileName = Path.GetFileName(path);
                    if (GetFilesFlat().TryGetValue(fileName, out var filePath))
                        return filePath;
                }
                return path;
            }

            public bool TryGetFile(string fileName, out string filePath)
            {
                filePath = null;
                // The folder can be deleted while it is visible
                if (!Directory.Exists(base.ConvertUrlToFullPath(EffectCompilerBase.DefaultSourceShaderFolder)))
                    return false;
                return GetFilesFlat().TryGetValue(fileName, out filePath);
            }

            private Dictionary<string, string> GetFilesFlat()
            {
                // Invalidate the cached result after 500ms
                var now = DateTime.Now;
                if (now > lastCheck + TimeSpan.FromMilliseconds(500))
                    this.filesFlat = null;

                var filesFlat = this.filesFlat;
                if (filesFlat is null)
                {
                    filesFlat = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var localBasePath = base.ConvertUrlToFullPath(EffectCompilerBase.DefaultSourceShaderFolder);
                    foreach (var file in Directory.GetFiles(localBasePath, "*", SearchOption.AllDirectories))
                        filesFlat[Path.GetFileName(file)] = file;
                    lastCheck = DateTime.Now;
                    this.filesFlat = filesFlat;
                }

                return filesFlat;
            }
        }
    }
}
