using Stride.Core.IO;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using System.Reactive.Disposables;
using NUnit.Framework;
using Stride.Shaders.Compiler;
using VL.Core;
using VL.Stride.Core;
using VL.Stride.Rendering;
using VL.Stride.Shaders.ShaderFX;
using ServiceRegistry = Stride.Core.ServiceRegistry;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// What the tests need of Stride, set up the way vvvv does it for its global services (<see cref="Initialization.GetGlobalStrideServices"/>):
/// database with the default bundle of VL.Stride.Runtime, a graphics device without a window, the effect system with the
/// effect compiler of vvvv. No game, no window. The shaders of the test project are made visible like the shaders folder of a package.
/// </summary>
static class StrideHarness
{
    static readonly Lazy<ServiceRegistry> services = new(Create);

    public static ServiceRegistry Services => services.Value;

    public static GraphicsDevice GraphicsDevice => Services.GetService<IGraphicsDeviceService>().GraphicsDevice;

    public static EffectSystem EffectSystem => Services.GetService<EffectSystem>();

    static readonly TestAppHost appHost = new();

    /// <summary>A context like the one of a node in a patch, with its own id.</summary>
    public static NodeContext NewNodeContext(string id)
    {
        var uniqueId = new UniqueId("test", id);
        var context = NodeContext.Create(appHost, uniqueId);
        nodeIds.Add(context, uniqueId);
        return context;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NodeContext, object> nodeIds = new();

    /// <summary>The persistent messages which are on a node made with <see cref="NewNodeContext"/>.</summary>
    public static IReadOnlyList<VL.Lang.Message> MessagesOf(NodeContext node)
    {
        nodeIds.TryGetValue(node, out var id);
        return Messages.Where(m => m.Location.Equals(id)).ToList();
    }

    /// <summary>The persistent messages (warnings and the like) nodes have put on the runtime of the test app host.</summary>
    public static IReadOnlyList<VL.Lang.Message> Messages => appHost.Runtime.Messages;

    /// <summary>
    /// Makes the app host current on the thread of the test, like vvvv does it before calling into a patch.
    /// </summary>
    public static AppHost.Frame MakeCurrent() => appHost.MakeCurrent();

    static CompositeDisposable owned = new();

    /// <summary>Lets the test dispose what it created on the GPU (effects, buffers) when it ends, see <see cref="StrideTestFixture"/>.</summary>
    public static T Own<T>(T resource) where T : IDisposable
    {
        owned.Add(resource);
        return resource;
    }

    public static void DisposeOwned()
    {
        var disposables = owned;
        owned = new CompositeDisposable();
        disposables.Dispose();
    }

    static ServiceRegistry Create()
    {
        // Done by the node factory of the shader nodes, keeps the pin attributes of the shaders out of the compiled shader
        ShaderMetadata.RegisterAdditionalShaderAttributes();
        var services = Initialization.GetGlobalStrideServices();
        var effectSystem = services.GetService<EffectSystem>();
        // Folder with a "shaders" folder, copied next to the test assembly
        effectSystem.EnsurePathIsVisible(AppContext.BaseDirectory);
        effectSystem.Update(default);
        return services;
    }

    /// <summary>
    /// The metadata of a shader of the test project, created like the node factory does it for the shaders of a path.
    /// </summary>
    public static ShaderMetadata GetShaderMetadata(string shaderName)
    {
        var effectSystem = EffectSystem;
        var fileProvider = effectSystem.GetFileProviderForSpecificPath(AppContext.BaseDirectory)
            ?? throw new InvalidOperationException("The shader path is not known to the effect system.");
        var file = fileProvider.ListFiles(EffectCompilerBase.DefaultSourceShaderFolder, shaderName + ".sdsl", VirtualSearchOption.AllDirectories).Single();
        return ShaderMetadata.CreateMetadata(shaderName, file, effectSystem.FileProvider, effectSystem.GetShaderSourceManager());
    }

    /// <summary>
    /// Compiles the effect of the instance and returns what the compiled shader reads for the variable: every key of the layout whose name starts with
    /// <c>Shader.Variable</c>, with the value the <paramref name="values"/> hold under it (<see cref="Missing"/> if they have no such key).
    /// The values are the parameters of the effect itself unless the renderer takes them from somewhere else, like the parameters of a material pass.
    /// </summary>
    public static IReadOnlyList<(string Key, object Value)> GetCompiledVariables(EffectInstance effect, string shader, string variable, ParameterCollection? values = null)
    {
        effect.UpdateEffect(GraphicsDevice);
        var prefix = shader + "." + variable;
        var result = new List<(string, object)>();
        foreach (var info in effect.Parameters.Layout.LayoutParameterKeyInfos)
        {
            var key = info.Key;
            if (key.Name != prefix && !key.Name.StartsWith(prefix + ".", StringComparison.Ordinal))
                continue;
            var present = values is null || values.ParameterKeyInfos.Any(i => i.Key.Name == key.Name);
            result.Add((key.Name, present ? GetValue(values ?? effect.Parameters, key) : Missing));
        }
        return result;
    }

    public static readonly object Missing = "<no such key in the parameters>";

    public static object GetValue(ParameterCollection parameters, ParameterKey key)
    {
        if (key is ValueParameterKey<Vector4> v4) return parameters.Get(v4);
        if (key is ValueParameterKey<int> i) return parameters.Get(i);
        if (key is ValueParameterKey<Color4> c) return parameters.Get(c);
        if (key is ValueParameterKey<float> f) return parameters.Get(f);
        return parameters.GetObject(key);
    }
}

/// <summary>
/// Makes the app host current for the test and disposes what the test handed to <see cref="StrideHarness.Own"/> afterwards.
/// </summary>
public abstract class StrideTestFixture
{
    AppHost.Frame appHostFrame;

    [SetUp]
    public void MakeAppHostCurrent() => appHostFrame = StrideHarness.MakeCurrent();

    [TearDown]
    public void ReleaseTestResources()
    {
        StrideHarness.DisposeOwned();
        appHostFrame.Dispose();
    }
}
