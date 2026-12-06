using System.Collections.Immutable;
using VL.Core;
using VL.Stride.Rendering;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The node descriptions of a shaders folder, made by the node factory of the shader nodes the way the compiler asks it for a folder (<c>ForPath</c>).
/// </summary>
static class ShaderFolders
{
    /// <summary>A folder of the test output with a <c>shaders</c> folder, like <c>collisions/own/first</c>.</summary>
    public static string Folder(string relativePath) => Path.Combine(AppContext.BaseDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Makes the folder visible to the effect system. Visible folders stay visible for the rest of the test run.</summary>
    public static void MakeVisible(string folder) => StrideHarness.EffectSystem.EnsurePathIsVisible(folder);

    /// <summary>
    /// The descriptions of the nodes the factory makes for the folder. Makes the folder visible, as the factory does.
    /// Every call builds new descriptions, like the cache does after a factory got invalidated.
    /// </summary>
    public static ImmutableArray<IVLNodeDescription> GetNodes(string folder)
    {
        var factory = new TestNodeFactory(folder);
        var impl = EffectShaderNodes.Init(StrideHarness.Services, factory);
        return impl.ForPath!(folder)(factory).Nodes;
    }

    public static IVLNodeDescription GetNode(string folder, string name) =>
        GetNodes(folder).Single(n => n.Name == name);

    sealed class TestNodeFactory : IVLNodeDescriptionFactory
    {
        public TestNodeFactory(string identifier) => Identifier = identifier;
        public string Identifier { get; }
        public string? FilePath => null;
        public ImmutableArray<IVLNodeDescription> NodeDescriptions => ImmutableArray<IVLNodeDescription>.Empty;
        public IObservable<object> Invalidated => System.Reactive.Linq.Observable.Never<object>();
        public IVLNodeDescriptionFactory? ForPath(string path) => null;
        public void Export(ExportContext exportContext) { }
    }
}
