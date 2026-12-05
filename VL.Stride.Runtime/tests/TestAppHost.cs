using System.Reactive;
using System.Reactive.Linq;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VL.Core;
using VL.Lang;
using LoggerFactory = VL.Core.Logging.LoggerFactory;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The least of an app host which the code of VL.Stride.Runtime needs: the global host, its services and a logger.
/// Everything else (type registry, node factories, serialization, patches) is not available.
/// </summary>
sealed class TestAppHost : AppHost
{
    public TestAppHost()
    {
        Services = new ServiceRegistry(this);
        Runtime = new TestRuntime();
        Services.RegisterService<IVLRuntime>(Runtime);
    }

    public TestRuntime Runtime { get; }

    public override string AppPath => Path.Combine(AppContext.BaseDirectory, "VL.Stride.Runtime.Tests.dll");
    public override ServiceRegistry Services { get; }
    public override ILogger DefaultLogger => NullLogger.Instance;
    public override IConfiguration Configuration => throw new NotSupportedException();
    public override IObservable<Unit> OnExit => Observable.Never<Unit>();
    public override bool IsDisposed => false;
    public override SynchronizationContext SynchronizationContext { get; } = new SynchronizationContext();
    public override TaskScheduler MainLoopTaskScheduler => TaskScheduler.Default;

    public override void TakeOwnership(IDisposable component) { }
    public override IDisposable KeepAlive() => System.Reactive.Disposables.Disposable.Empty;
    public override string GetDocumentPath(UniqueId documentId) => AppPath;
    public override string? GetPackagePath(string packageId) => null;

    public override TypeRegistry TypeRegistry => throw new NotSupportedException();
    public override NodeFactoryRegistry NodeFactoryRegistry => throw new NotSupportedException();
    public override NodeFactoryCache NodeFactoryCache => throw new NotSupportedException();
    public override IVLFactory Factory => throw new NotSupportedException();
    public override LoggerFactory LoggerFactory => throw new NotSupportedException();
    public override IVLObject App => throw new NotSupportedException();
    public override object? CreateInstance(IVLTypeInfo type, NodeContext? nodeContext = null, IReadOnlyDictionary<string, object?>? arguments = null) => throw new NotSupportedException();
    public override object? GetDefaultValue(IVLTypeInfo type) => throw new NotSupportedException();
    public override PluginInfo LoadPlugin(string path) => throw new NotSupportedException();
    protected override void OnException(ExceptionDispatchInfo exceptionDispatchInfo) => exceptionDispatchInfo.Throw();
    internal override SerializationService SerializationService => throw new NotSupportedException();
    internal override NodeContext RootContext => throw new NotSupportedException();
}

/// <summary>
/// The runtime of the test app host: collects the persistent messages nodes add to it (<see cref="NodeContext.AddPersistentMessage"/>), the way the runtime of the
/// editor shows them. Everything else is ignored. The interface has an internal member, which VL.Core makes visible to this assembly.
/// </summary>
public sealed class TestRuntime : IVLRuntime
{
    readonly List<Message> messages = new();

    /// <summary>The persistent messages which are on now.</summary>
    public IReadOnlyList<Message> Messages
    {
        get { lock (messages) return messages.ToList(); }
    }

    public bool IsRunning => true;

    public void ReportException(Exception exception) { }

    public void AddMessage(Message message) { }

    public IDisposable AddPersistentMessage(Message message)
    {
        lock (messages) messages.Add(message);
        return System.Reactive.Disposables.Disposable.Create(() => { lock (messages) messages.Remove(message); });
    }

    [Obsolete("Use AddPersistentMessage")]
    public void TogglePersistentUserRuntimeMessage(Message message, bool on) { }

    bool IVLRuntime.TryGetLocation(Exception exception, out UniqueId id)
    {
        id = default;
        return false;
    }
}
