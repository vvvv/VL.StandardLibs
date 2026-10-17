#nullable enable
using Microsoft.Extensions.Logging;
using Stride.Core;
using Stride.Rendering;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reactive.Linq;
using VL.Core;
using VL.Core.Diagnostics;

namespace VL.Stride.Rendering
{
    /// <summary>
    /// A shader file name which exists in more than one visible shaders folder. Stride loads a shader class by name from the first visible folder,
    /// so the other files are silently ignored when effects are compiled, whatever the node of their folder shows.
    /// </summary>
    static class ShaderCollisions
    {
        /// <summary>
        /// The warnings for a shader node: one for its own shader file and one for each base shader whose file is in several visible folders.
        /// </summary>
        public static ImmutableArray<Message> GetMessages(IServiceRegistry? serviceRegistry, ShaderMetadata? shaderMetadata, string shaderName)
        {
            var effectSystem = serviceRegistry?.GetService<EffectSystem>();
            if (effectSystem is null || shaderMetadata is null)
                return ImmutableArray<Message>.Empty;

            var messages = ImmutableArray.CreateBuilder<Message>();
            foreach (var name in GetShaderNames(shaderMetadata, shaderName))
            {
                var files = effectSystem.FindShaderFiles(name);
                if (files.Count < 2)
                    continue;

                var isBase = name != shaderName;
                var text = $"{(isBase ? "The base shader" : "The shader")} {name} exists in {files.Count} visible shader folders:{Environment.NewLine}"
                    + string.Join(Environment.NewLine, files)
                    + $"{Environment.NewLine}Stride compiles the one in {files[0]}.";
                if (!isBase && !string.Equals(shaderMetadata.FilePath, files[0], StringComparison.OrdinalIgnoreCase))
                    text += $" This node was made from {shaderMetadata.FilePath}.";
                messages.Add(new Message(MessageType.Warning, text));

                LogOnce(name, files);
            }
            return messages.ToImmutable();
        }

        /// <summary>
        /// Raises when a folder which has one of the files the shader depends on becomes visible: the node description of the shader then needs to be built again.
        /// Makes the warnings independent of the order the folders are made visible in.
        /// </summary>
        public static IObservable<object> GetChanges(IServiceRegistry serviceRegistry, ShaderMetadata shaderMetadata, string shaderName, string? ownPath)
        {
            var effectSystem = serviceRegistry.GetService<EffectSystem>();
            if (effectSystem is null)
                return Observable.Empty<object>();

            var names = GetShaderNames(shaderMetadata, shaderName);
            return EffectSystemExtensions.ShaderFolderBecameVisible
                .Where(path => !string.Equals(path, ownPath, StringComparison.OrdinalIgnoreCase) && names.Any(n => effectSystem.HasShaderFile(path, n)))
                .Select(path => (object)path);
        }

        /// <summary>The shader itself and the shaders it inherits from (not the ones of Stride, those are no files of a visible folder).</summary>
        static ImmutableArray<string> GetShaderNames(ShaderMetadata shaderMetadata, string shaderName)
        {
            var names = new List<string> { shaderName };
            foreach (var baseShader in shaderMetadata.ParsedShader?.BaseShaders ?? Array.Empty<ParsedShader>())
            {
                var baseName = baseShader.ShaderClass?.Name?.Name;
                if (!string.IsNullOrWhiteSpace(baseName) && !names.Contains(baseName))
                    names.Add(baseName);
            }
            return names.ToImmutableArray();
        }

        static readonly HashSet<string> logged = new();

        static void LogOnce(string name, IReadOnlyList<string> files)
        {
            lock (logged)
            {
                if (!logged.Add(string.Join("|", files.Prepend(name))))
                    return;
            }
            try
            {
                AppHost.Global.DefaultLogger.LogWarning("The shader {ShaderName} exists in {Count} visible shader folders: {Files}. Stride compiles the one in {Used}.",
                    name, files.Count, string.Join(", ", files), files[0]);
            }
            catch (InvalidOperationException)
            {
                // No global app host, nobody to tell
            }
        }
    }
}
