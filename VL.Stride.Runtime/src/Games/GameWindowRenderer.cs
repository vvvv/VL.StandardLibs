// Modified version of Stride.Games.GameWindowRenderer using GameWindowRendererManager.
// This class should be kept internal

using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Games;
using Stride.Graphics;
using Stride.Input;
using Stride.Rendering;
using Stride.Rendering.Compositing;
using System;
using System.IO;
using System.Reactive.Disposables;
using System.Threading;
using System.Threading.Tasks;
using VL.Core.Utils;
using VL.Stride.Graphics;
using VL.Stride.Input;
using VL.Stride.Rendering;

namespace VL.Stride.Games
{
    public interface IPresentCallIntercept
    {
        void Present(GraphicsPresenter presenter);
    }

    /// <summary>
    /// A GameSystem that allows to draw to another window or control. Currently only valid on desktop with Windows.Forms.
    /// </summary>
    public class GameWindowRenderer : GameSystemBase
    {
        private readonly SerialDisposable FDarkModeSubscription = new();
        private readonly int inputPriority;
        private readonly ILogger logger;
        private GraphicsPresenter savedPresenter;
        private bool beginDrawOk;
        private bool firstFramePresented;
        private TaskCompletionSource<byte[]> pendingCapture;

        /// <summary>
        /// Initializes a new instance of the <see cref="GameWindowRenderer" /> class.
        /// </summary>
        /// <param name="registry">The registry.</param>
        /// <param name="gameContext">The window context.</param>
        /// <param name="inputPriority">The priority of the input devices. Larger means higher priority when selecting the first device of some type.</param>
        /// <param name="logger">The logger.</param>
        public GameWindowRenderer(IServiceRegistry registry, GameContext gameContext, int inputPriority, ILogger logger)
            : base(registry)
        {
            GameContext = gameContext;
            this.logger = logger;
            WindowManager = new GameWindowRendererManager();
            FDarkModeSubscription.DisposeBy(this);
            this.inputPriority = inputPriority;
        }

        /// <summary>
        /// Gets the underlying native window.
        /// </summary>
        /// <value>The underlying native window.</value>
        public GameContext GameContext { get; private set; }

        /// <summary>
        /// Gets the window.
        /// </summary>
        /// <value>The window.</value>
        public GameWindow Window { get; private set; }

        /// <summary>
        /// Gets or sets the presenter.
        /// </summary>
        /// <value>The presenter.</value>
        public GraphicsPresenter Presenter { get; protected set; }

        /// <summary>
        /// Gets the window manager.
        /// </summary>
        /// <value>
        /// The window manager.
        /// </value>
        public GameWindowRendererManager WindowManager { get; private set; }

        /// <summary>
        /// Gets or sets the present call intercept. Can be set to manage the present call on your own.
        /// </summary>
        public IPresentCallIntercept PresentCallIntercept { get; set; }
        public IInputSource InputSource { get; private set; }

        /// <summary>
        /// Needed for stereoscopic rendering. If set, the swap chain will be created with stereoscopic support.
        /// </summary>
        public VRRendererSettings VRSettings { get; internal set; }

        public override void Initialize()
        {
            var gamePlatform = Services.GetService<IGamePlatform>();
            //GameContext.RequestedWidth = WindowManager.PreferredBackBufferWidth;
            //GameContext.RequestedHeight = WindowManager.PreferredBackBufferHeight;
            Window = gamePlatform.CreateWindow(GameContext);
            Window.SetSize(new Int2(WindowManager.PreferredBackBufferWidth, WindowManager.PreferredBackBufferHeight));

            var inputManager = Services.GetService<InputManager>();
            var inputSource = InputSource = InputSourceFactory.NewWindowInputSource(GameContext);
            inputManager.AddWithPriority(inputSource, inputPriority);
            VLGame.FixKeyboardDevice(inputManager, Window, inputSource);

            FDarkModeSubscription.Disposable = DarkTitleBarClass.Install(Window.NativeWindow.Handle);

            base.Initialize();

            // Fetches graphics device
            ((IContentable)this).LoadContent();
            // Presenter might get accessed before first BeginDraw (to fetch back buffer for example), so we need to ensure it is created here already
            EnsurePresenter();
        }

        public void Close()
        {
            Destroy();
        }

        protected override void Destroy()
        {
            // A capture waits for a frame which won't come
            Interlocked.Exchange(ref pendingCapture, null)?.TrySetException(new InvalidOperationException("The window was closed before its next frame."));

            if (InputSource != null)
            {
                var inputManager = Services.GetService<InputManager>();
                inputManager.Sources.Remove(InputSource); // Will dispose the input source
                InputSource = null;
            }


            if (Presenter != null)
            {
                // Make sure that the Presenter is reverted to window before shuting down
                // otherwise the Direct3D11.Device will generate an exception on Dispose()
                Presenter.IsFullScreen = false;
                Presenter.Dispose(); 
            }
            Presenter = null;

            WindowManager?.Dispose();
            WindowManager = null;
            Window?.Dispose();
            Window = null;

            base.Destroy();
        }

        protected virtual void EnsurePresenter()
        {
            var stereographicVrDevice = VRSettings?.VRDevice as StereoscopicSettings.StereoscopicVRDevice;
            var shouldUseStereoscopicSwapChain = stereographicVrDevice is not null && stereographicVrDevice.StereoAvailable;
            var usesStereoscopicSwapChain = Presenter is StereoscopicSwapChainGraphicsPresenter;

            if (Presenter == null || shouldUseStereoscopicSwapChain != usesStereoscopicSwapChain)
            {
                Presenter?.Dispose(); 
                Presenter = null;

                var presentationParameters = new PresentationParameters(
                    WindowManager.PreferredBackBufferWidth,
                    WindowManager.PreferredBackBufferHeight,
                    Window.NativeWindow,
                    WindowManager.PreferredBackBufferFormat)
                {
                    DepthStencilFormat = WindowManager.PreferredDepthStencilFormat,
                    PresentationInterval = PresentInterval.Immediate,
                    MultisampleCount = WindowManager.PreferredMultisampleCount,
                    OutputColorSpace = WindowManager.PreferredOutputColorSpace,
                };

                if (shouldUseStereoscopicSwapChain)
                {
                    logger.LogDebug("Setting up steroscopic swap chain.");
                    Presenter = new StereoscopicSwapChainGraphicsPresenter(GraphicsDevice, presentationParameters);
                    // Make it aware of actual swap chain
                    stereographicVrDevice.Presenter = Presenter;
                }
                
                if (Presenter is null)
                {
                    Presenter = new SwapChainGraphicsPresenter(GraphicsDevice, presentationParameters);
                }

                WindowManager.Initialize(this, GraphicsDevice, Services.GetService<IGraphicsDeviceFactory>());
            }
            WindowManager.EnsureBackBufferHasCorrectSize();
        }

        public override bool BeginDraw()
        {
            if (GraphicsDevice != null && (Window.Visible || !firstFramePresented))
            {
                savedPresenter = GraphicsDevice.Presenter;

                EnsurePresenter();

                GraphicsDevice.Presenter = Presenter;

                // Perform begin of frame presenter operations
                var commandList = Game.GraphicsContext.CommandList;
                if (Presenter.DepthStencilBuffer != null)
                    commandList.ResourceBarrierTransition(Presenter.DepthStencilBuffer, GraphicsResourceState.DepthWrite);
                if (Presenter.BackBuffer != null)
                    commandList.ResourceBarrierTransition(Presenter.BackBuffer, GraphicsResourceState.RenderTarget);

                Presenter.BeginDraw(commandList);

                beginDrawOk = true;
                return true;
            }

            beginDrawOk = false;
            return false;
        }

        public override void EndDraw()
        {
            if (beginDrawOk)
            {
                if (Window.NativeWindow.NativeWindow is IHasCustomTitleBar customTitleBar)
                {
                    var renderContext = RenderContext.GetShared(Services);
                    var renderDrawContext = renderContext.GetThreadContext();
                    using (renderDrawContext.PushRenderTargetsAndRestore())
                    {
                        renderDrawContext.CommandList.SetRenderTargetAndViewport(null, Presenter.BackBuffer);
                        customTitleBar.DrawTitleBarButtons(renderDrawContext);
                    }
                }

                // We'd like to call Present() here like in the original code, however that would be too early
                // in case other game systems want to draw into our backbuffer (like GameProfilingSystem).
                // Present();
                var game = (VLGame)Game;
                game.PendingPresentCalls.Add(this);

                if (savedPresenter != null)
                {
                    GraphicsDevice.Presenter = savedPresenter;
                }
            }
        }

        /// <summary>
        /// The next frame of the window as a PNG, taken from the back buffer before it is presented, so without the screen (<see cref="ToPng"/>).
        /// For the screenshots of vvvv's automation mode.
        /// </summary>
        internal Task<byte[]> CaptureNextFrameAsync(CancellationToken cancellationToken)
        {
            var capture = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref pendingCapture, capture)?.TrySetCanceled();
            return capture.Task.WaitAsync(cancellationToken);
        }

        /// <summary>
        /// A back buffer as an 8-bit PNG. The formats a PNG can't have are drawn into one which it can: a float back buffer holds linear values,
        /// which an sRGB target encodes; a 10-bit one holds them encoded already (gamma 2.2, or PQ for HDR10, whose picture then shows the
        /// code values, not tone mapped), so they are kept as they are.
        /// </summary>
        internal static byte[] ToPng(GraphicsContext graphicsContext, Texture backBuffer)
        {
            var commandList = graphicsContext.CommandList;
            var allocator = graphicsContext.Allocator;
            // A shader can't read the back buffer of a swap chain: a copy of it first, resolved if it is multisampled
            var copy = allocator.GetTemporaryTexture2D(backBuffer.ViewWidth, backBuffer.ViewHeight, backBuffer.Format, TextureFlags.ShaderResource);
            var converted = default(Texture);
            try
            {
                if (backBuffer.IsMultiSampled)
                    commandList.CopyMultisample(backBuffer, 0, copy, 0);
                else
                    commandList.Copy(backBuffer, copy);

                var image = copy;
                if (backBuffer.Format is not (PixelFormat.R8G8B8A8_UNorm or PixelFormat.R8G8B8A8_UNorm_SRgb or PixelFormat.B8G8R8A8_UNorm or PixelFormat.B8G8R8A8_UNorm_SRgb))
                {
                    var format = backBuffer.Format is PixelFormat.R10G10B10A2_UNorm ? PixelFormat.R8G8B8A8_UNorm : PixelFormat.R8G8B8A8_UNorm_SRgb;
                    converted = allocator.GetTemporaryTexture2D(backBuffer.ViewWidth, backBuffer.ViewHeight, format, TextureFlags.ShaderResource | TextureFlags.RenderTarget);
                    commandList.SetRenderTargetAndViewport(null, converted);
                    graphicsContext.DrawTexture(copy);
                    image = converted;
                }

                using var stream = new MemoryStream();
                image.Save(commandList, stream, ImageFileType.Png);
                return stream.ToArray();
            }
            finally
            {
                allocator.ReleaseReference(copy);
                if (converted != null)
                    allocator.ReleaseReference(converted);
            }
        }

        // Called by VLGame at the very end to ensure that other game systems (like the GameProfilingSystem) were able to post their draw commands
        internal void Present()
        {
            if (beginDrawOk)
            {
                // Perform end of frame presenter operations
                var commandList = Game.GraphicsContext.CommandList;
                Presenter.EndDraw(commandList, present: true);

                if (Interlocked.Exchange(ref pendingCapture, null) is { } capture)
                {
                    try
                    {
                        capture.TrySetResult(ToPng(Game.GraphicsContext, Presenter.BackBuffer));
                    }
                    catch (Exception e)
                    {
                        capture.TrySetException(e);
                    }
                }

                if (Presenter.BackBuffer != null)
                    commandList.ResourceBarrierTransition(Presenter.BackBuffer, GraphicsResourceState.Present);

                try
                {
                    if (PresentCallIntercept is null)
                        Presenter.Present();
                    else
                        PresentCallIntercept.Present(Presenter);
                }
                catch (GraphicsDeviceException ex)
                {
                    if (ex.Status != GraphicsDeviceStatus.Removed && ex.Status != GraphicsDeviceStatus.Reset)
                    {
                        throw;
                    }
                }

                beginDrawOk = false;

                // Now that we presented the first frame, we can make the window visible if it isn't already.
                // In earlier code this was done in Initialize() and led to the window being shown before the first frame was actually presented, causing a white or black flash.
                if (!firstFramePresented)
                {
                    firstFramePresented = true;
                    if (!Window.Visible)
                    {
                        Window.Visible = true;
                        Window.BringToFront();
                    }
                }
            }
        }
    }
}
