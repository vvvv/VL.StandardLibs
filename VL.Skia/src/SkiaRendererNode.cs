#nullable enable
using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using VL.Core;
using VL.Core.Commands;
using VL.Core.Diagnostics;
using VL.Core.Import;
using VL.Core.Windowing;
using VL.Lang.PublicAPI;
using VL.Lib.Reactive;
using SkiaSharp;
using VL.Skia;
using Keys = VL.Lib.IO.Keys;

namespace Graphics.Skia;

/// <summary>
/// Internal renderer node. Only visible to VL.Skia. On patch side only ILayer related things (Space, Clear, PerfMeter) are built on top.
/// </summary>
[ProcessNode]
[Smell(SymbolSmell.Internal)]
public sealed class SkiaRendererNode : IDisposable
{
    private readonly SkiaRenderer _renderer;
    private readonly CompositeDisposable _disposables = new();
    private readonly IObservable<FormBoundsNotification> _formBoundsNotifications;
    private readonly ICommandList _ourCommands;
    private bool _disposed;
    private bool _lastShowCursor = true;
    private bool _lastVSync = true;
    private string? _lastTitle;
    private ICommandList? _lastCommands;
    private bool _lastEnableKeyboardShortcuts;

    public SkiaRendererNode(NodeContext nodeContext,
                           Rectangle bounds,
                           [DefaultValue(true)] bool saveBounds,
                           bool boundToDocument,
                           bool dialogIfDocumentChanged,
                           IChannel<bool> showPerfMeter,
                           IChannel<bool> alwaysOnTop,
                           IChannel<bool> extendIntoTitleBar)
    {
        _renderer = new SkiaRenderer(nodeContext, AppWindowOptions.Default with
        {
            Title = "Skia",
            IsAlwaysOnTop = alwaysOnTop.Value
        });
        var window = _renderer.Window;

        if (!bounds.IsEmpty)
            _renderer.SetBounds(new Stride.Core.Mathematics.RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height));

        _formBoundsNotifications = _renderer.BoundsStream
            .Select(r => new FormBoundsNotification(r, _renderer));

        // Always on top and the title bar: set by the patch through the channels, by the user through the system menu of the window
        _disposables.Add(alwaysOnTop.Subscribe(v =>
        {
            if (!window.IsDisposed)
                window.IsAlwaysOnTop = v;
        }));
        var titleBar = window.GetFeature<IWindowTitleBar>();
        if (titleBar != null)
        {
            _disposables.Add(extendIntoTitleBar.Subscribe(v =>
            {
                if (!window.IsDisposed)
                    titleBar.ExtendIntoTitleBar = v;
            }));
        }
        _disposables.Add(window.Notifications.Subscribe(n =>
        {
            if (n is WindowAlwaysOnTopChangedNotification onTop)
                alwaysOnTop.Value = onTop.IsAlwaysOnTop;
            else if (n is WindowTitleBarChangedNotification titleBarChanged)
                extendIntoTitleBar.Value = titleBarChanged.ExtendIntoTitleBar;
        }));

        _disposables.Add(window.Notifications.Subscribe(n =>
        {
            if (n is not WindowCloseRequestedNotification close)
                return;

            // if not exported: cancel and hide. User can then show the window again via SetWindowMode
            var isExported = nodeContext.AppHost.IsExported;
            var hide = !isExported;
            var cancel = !isExported;
            if (boundToDocument && !isExported)
            {
                cancel = SessionNodes.CurrentSolution == SessionNodes.CloseDocumentOfNode(nodeContext.Stack.LastOrDefault(), dialogIfDocumentChanged);
                hide = false;
            }
            close.Handled = cancel;
            if (hide)
            {
                _renderer.Hidden = true;
                window.Visible = false;
            }
        }));

        var showPatchOfNodeCmd = Command.Create(() => SessionNodes.ShowPatchOfNode(nodeContext.Stack.LastOrDefault()));
        var toggleFullscreenCmd = Command.Create(() => window.IsFullscreen = !window.IsFullscreen);
        var makeScreenshotCmd = Command.Create(() =>
        {
            if (window.NativeHandle.Kind == NativeWindowKind.Win32)
                nodeContext.AppHost.Services.GetService<IScreenshotService>()?.ScreenshotHandle(window.NativeHandle.Handle);
        });
        var togglePerfMeterCmd = Command.Create(() => showPerfMeter.Value = !showPerfMeter.Value);
        _ourCommands = CommandList.Create(
            new(SessionNodes.OneUp, showPatchOfNodeCmd),
            new(Keys.Control | Keys.D1, showPatchOfNodeCmd),
            new(Keys.F11, toggleFullscreenCmd),
            new(Keys.Alt | Keys.Enter, toggleFullscreenCmd),
            new(Keys.Control | Keys.D2, makeScreenshotCmd),
            new(Keys.F2, togglePerfMeterCmd)
            );

        window.Visible = true;
        window.Activate();

        var session = IDevSession.Current;
        if (session != null && saveBounds)
        {
            // Only what moves or sizes the window once it shows goes into the patch. The bounds it opens with are the pin's, or
            // the default it picked: writing those would change a patch nobody touched.
            var writeBounds = _renderer.BoundsStream
                .DistinctUntilChanged()
                .Skip(1)
                .Throttle(TimeSpan.FromSeconds(0.5))
                .ObserveOn(nodeContext.AppHost.SynchronizationContext)
                .Subscribe(r =>
                {
                    if (!window.IsDisposed && !window.IsFullscreen)
                        session.CurrentSolution
                            .SetPinValue(nodeContext.Stack, "Bounds", new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height))
                            .Confirm(VL.Model.SolutionUpdateKind.DontCompile);
                });
            _disposables.Add(writeBounds);
        }

        // For the screenshots of vvvv's automation mode
        _disposables.Add(CapturableWindows.Register(new CapturableWindow(this, nodeContext.AppHost.SynchronizationContext)));
    }

    /// <summary>
    /// Bounds in DIP.
    /// </summary>
    public IObservable<FormBoundsNotification> FormBoundsNotifications => _formBoundsNotifications;

    /// <summary>
    /// The window the renderer draws into.
    /// </summary>
    public IAppWindow Window => _renderer.Window;

    /// <summary>
    /// Current client rectangle in DIP.
    /// </summary>
    public RectangleF ClientBounds
    {
        get
        {
            var r = _renderer.ClientBounds;
            return new RectangleF(r.X, r.Y, r.Width, r.Height);
        }
    }

    /// <inheritdoc cref="IWindowTitleBar.InteractionWidth" />
    public int InteractionWidth
    {
        set
        {
            if (!_renderer.Window.IsDisposed && _renderer.Window.GetFeature<IWindowTitleBar>() is { } titleBar)
                titleBar.InteractionWidth = value;
        }
    }

    public void Update(ILayer? input,
                       [DefaultValue("Skia")] string title,
                       [DefaultValue(true)] bool showCursor,
                       [DefaultValue(true)] bool vSync,
                       ICommandList? commands,
                       [DefaultValue(true)] bool enableKeyboardShortcuts,
                       [DefaultValue(true)] bool enabled,
                       out float renderTime)
    {
        var window = _renderer.Window;
        if (_disposed || window.IsDisposed)
        {
            renderTime = 0;
            return;
        }

        if (!string.Equals(_lastTitle, title, StringComparison.Ordinal))
        {
            _lastTitle = title;
            window.Title = title;
        }

        if (_lastShowCursor != showCursor)
        {
            _lastShowCursor = showCursor;
            window.Cursor = showCursor ? WindowCursor.Default : WindowCursor.Hidden;
        }

        if (_lastVSync != vSync)
        {
            _lastVSync = vSync;
            _renderer.VSync = vSync;
        }

        if (!ReferenceEquals(_lastCommands, commands) || _lastEnableKeyboardShortcuts != enableKeyboardShortcuts)
        {
            _lastCommands = commands;
            _lastEnableKeyboardShortcuts = enableKeyboardShortcuts;
            if (enableKeyboardShortcuts)
                _renderer.CommandList = CommandList.CombineRange([commands, _ourCommands, SessionNodes.DevCommands]);
            else
                _renderer.CommandList = commands;
        }

        _renderer.Input = input;
        if (enabled)
            _renderer.Update();

        renderTime = _renderer.RenderTime;
    }

    /// <summary>
    /// The window, rendered again into an image on its own thread (<see cref="SkiaRenderer.RenderToImage"/>).
    /// </summary>
    private sealed class CapturableWindow(SkiaRendererNode node, SynchronizationContext windowThread) : ICapturableWindow
    {
        public string Title => node._lastTitle ?? "Skia";

        public Task<byte[]?> CapturePngAsync(CancellationToken cancellationToken)
        {
            var png = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            windowThread.Post(_ =>
            {
                try
                {
                    using var image = node._renderer.RenderToImage();
                    using var data = image?.Encode(SKEncodedImageFormat.Png, 100);
                    png.TrySetResult(data?.ToArray());
                }
                catch (Exception e)
                {
                    png.TrySetException(e);
                }
            }, null);
            return png.Task.WaitAsync(cancellationToken);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _disposables.Dispose();
        _renderer.Dispose();
    }
}
