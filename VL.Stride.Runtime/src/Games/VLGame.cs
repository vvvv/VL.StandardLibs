using Stride.Core.Collections;
using Stride.Core.Diagnostics;
using Stride.Core.IO;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Engine.Design;
using Stride.Games;
using Stride.Graphics;
using Stride.Input;
using Stride.Shaders.Compiler;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using VL.Core;
using VL.Core.Diagnostics;
using VL.Lib.Basics.Video;
using VL.Lib.Reactive;
using VL.Stride.Core;
using VL.Stride.Engine;
using VL.Stride.Rendering;
using DeviceCreationFlags = Stride.Graphics.DeviceCreationFlags;

namespace VL.Stride.Games
{
    public class VLGame : Game, IGraphicsDeviceProvider
    {
        internal record struct GameContextParams(NodeContext NodeContext, IChannel<bool> AlwaysOnTop, IChannel<bool> ExtendIntoTitleBar, AppContextType AppContextType, int RequestedWidth, int RequestedHeight, bool IsUserManagingRun);
        internal static Func<GameContextParams, GameContext> VLGameContextFactory;
        internal static Action<GameWindow, int> SetTitleBarInteractionWidth;
        internal static Action<GameWindow> BringToFront;
        internal static Action<InputManager, GameWindow, IInputSource> FixKeyboardDevice;
        internal static Func<GameWindow, Int2> GetWindowPositionInScreenCoordinates;

        public static Func<Vector2> GetCursorPos;

        internal static GameContext CreateGameContext(NodeContext nodeContext, IChannel<bool> alwaysOnTop, IChannel<bool> extendIntoTitleBar, AppContextType appContextType, int requestedWidth = 0, int requestedHeight = 0, bool isUserManagingRun = false)
        {
            if (VLGameContextFactory is null)
                throw new InvalidOperationException("VL Stride init routines didn't run yet.");

            return VLGameContextFactory(new(nodeContext, alwaysOnTop, extendIntoTitleBar, appContextType, requestedWidth, requestedHeight, isUserManagingRun));
        }

        private readonly TimeSpan maximumElapsedTime = TimeSpan.FromMilliseconds(2000.0);
        private TimeSpan accumulatedElapsedGameTime;
        private bool forceElapsedTimeToZero;

        internal readonly SchedulerSystem SchedulerSystem;
        public bool CaptureFrame { get; set; }

        /// <summary>
        /// Whether a frame waits for the effects it needs, instead of drawing without them while they compile in the background. Off by default,
        /// so that the patch keeps running while effects compile. The command line flag --compile-effects-synchronously sets it (VL.Stride's
        /// Initialization): the help patch tests use it to wait for the effects of a patch, their log messages and the frames drawn with them.
        /// </summary>
        internal bool CompileEffectsSynchronously { get; set; }

        /// <summary>
        /// Whether all windows of the game present without waiting for vsync, whatever their present interval says. Off by default. The command
        /// line flag --no-vsync sets it (VL.Stride's Initialization): test runs like the help patch tests must not depend on the display, and while
        /// Windows has turned the displays off a present which waits for vsync takes about 250 ms. Set it before the game runs.
        /// </summary>
        internal bool NoVSync { get; set; }

        private bool captureInProgress;
        private readonly NodeFactoryRegistry NodeFactoryRegistry;

        internal event EventHandler BeforeDestroy;

        internal event EventHandler DrawStarted;
        internal event EventHandler DrawEnded;  // NEW: Raised after all rendering is complete

        public VLGame(NodeFactoryRegistry nodeFactoryRegistry)
        {
            NodeFactoryRegistry = nodeFactoryRegistry;

            SchedulerSystem = new SchedulerSystem(Services);
            Services.AddService(SchedulerSystem);

            // for now we don't let the user decide upon the colorspace
            // as we'd need to either recreate all textures and swapchains in that moment or make sure that these weren't created yet.
            GraphicsDeviceManager.PreferredColorSpace = ColorSpace.Linear;
        }

        GraphicsDeviceType IGraphicsDeviceProvider.Type => GraphicsDevice.Platform == GraphicsPlatform.Direct3D11 ? GraphicsDeviceType.Direct3D11 : GraphicsDeviceType.None;

        nint IGraphicsDeviceProvider.NativePointer => SharpDXInterop.GetNativeDevice(GraphicsDevice) is SharpDX.Direct3D11.Device d3d11 ? d3d11.NativePointer : default;

        bool IGraphicsDeviceProvider.UseLinearColorspace => GraphicsDevice.ColorSpace == ColorSpace.Linear;

        protected override LogListener GetLogListener()
        {
            // Our logging system is already hooked up, we must not do it multiple times!
            return null;
        }

        protected override void Destroy()
        {
            BeforeDestroy?.Invoke(this, EventArgs.Empty);
            // The native device is held over Stride's release of it, so that what outlived the game on it can be seen when the statistics
            // are unregistered (GraphicsDevices.Released)
            var nativeDevice = deviceStatistics is not null && GraphicsDevice is not null ? ((IGraphicsDeviceProvider)this).NativePointer : 0;
            if (nativeDevice != 0)
                Marshal.AddRef(nativeDevice);
            try
            {
                base.Destroy();
            }
            finally
            {
                deviceStatistics?.Release(nativeDevice);
                if (nativeDevice != 0)
                    Marshal.Release(nativeDevice);
            }
        }

        public TimeSpan ElapsedUserTime;

        // Used to post-pone the present calls to the very end of a frame
        internal readonly List<GameWindowRenderer> PendingPresentCalls = new List<GameWindowRenderer>();

        // Used by performance meter (F2) to display the number of references on the device
        public int DeviceRefCount
        {
            get
            {
                var nativeDevice = SharpDXInterop.GetNativeDevice(GraphicsDevice) as SharpDX.IUnknown;
                if (nativeDevice != null)
                {
                    nativeDevice.AddReference();
                    return nativeDevice.Release();
                }
                return 0;
            }
        }

        protected override void PrepareContext()
        {
            base.PrepareContext();

            // Copied from base method but without asset database initialization as we did that already

            var renderingSettings = new RenderingSettings();
            if (Content.Exists(GameSettings.AssetUrl))
            {
                WriteSettings(this, Content.Load<GameSettings>(GameSettings.AssetUrl));

                renderingSettings = Settings.Configurations.Get<RenderingSettings>();

                // Set ShaderProfile even if AutoLoadDefaultSettings is false (because that is what shaders in effect logs are compiled against, even if actual instantiated profile is different)
                if (renderingSettings.DefaultGraphicsProfile > 0)
                {
                    var deviceManager = (GraphicsDeviceManager)graphicsDeviceManager;
                    if (!deviceManager.ShaderProfile.HasValue)
                        deviceManager.ShaderProfile = renderingSettings.DefaultGraphicsProfile;
                }

                Services.AddService<IGameSettingsService>(this);
            }

            // Load several default settings
            if (AutoLoadDefaultSettings)
            {
                var deviceManager = (GraphicsDeviceManager)graphicsDeviceManager;
                if (renderingSettings.DefaultGraphicsProfile > 0)
                {
                    deviceManager.PreferredGraphicsProfile = new[] { renderingSettings.DefaultGraphicsProfile };
                }

                if (renderingSettings.DefaultBackBufferWidth > 0) deviceManager.PreferredBackBufferWidth = renderingSettings.DefaultBackBufferWidth;
                if (renderingSettings.DefaultBackBufferHeight > 0) deviceManager.PreferredBackBufferHeight = renderingSettings.DefaultBackBufferHeight;

                deviceManager.PreferredColorSpace = renderingSettings.ColorSpace;
            }

            [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Settings")]
            static extern void WriteSettings(Game game, GameSettings settings);
        }

        protected override void OnWindowCreated()
        {
            Window.AllowUserResizing = true;
            base.OnWindowCreated();
        }

        protected override void Initialize()
        {
            Settings.EffectCompilation = EffectCompilationMode.Local;
            Settings.RecordUsedEffects = false;

            // Game.Initialize creates the input system and initializes it later in the same call: guard it when it is added
            EventHandler<TrackingCollectionChangedEventArgs> guardInput = null;
            guardInput = (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Add && e.Item is InputSystem inputSystem)
                {
                    GameSystems.CollectionChanged -= guardInput;
                    GamepadScanGuard.Install(inputSystem.Manager);
                }
            };
            GameSystems.CollectionChanged += guardInput;
            try
            {
                base.Initialize();
            }
            finally
            {
                GameSystems.CollectionChanged -= guardInput;
            }

            // Every presenter of the device reads this tag before its own present interval. The device doesn't exist yet: the game creates it
            // after Initialize, and may create it again
            if (NoVSync)
                GraphicsDeviceManager.DeviceCreated += (_, _) => GraphicsDeviceManager.GraphicsDevice.Tags.Set(GraphicsPresenter.ForcedPresentInterval, PresentInterval.Immediate);

            GameSystems.Add(SchedulerSystem);

            // Setup the effect compiler with our file provider so we can attach shader lookup paths per document
            EffectSystem.InstallEffectCompilerWithCustomPaths();
            if (CompileEffectsSynchronously)
                ((EffectCompilerCache)EffectSystem.Compiler).CompileEffectAsynchronously = false;

            // For the stats of vvvv's automation mode
            deviceStatistics = new DeviceStatistics(this);
        }

        private DeviceStatistics deviceStatistics;

        /// <summary>
        /// Stride's device: its resources as Stride keeps them (<c>GraphicsDevice.Resources</c>), by type.
        /// </summary>
        private sealed class DeviceStatistics : IGraphicsDeviceStatistics
        {
            private readonly VLGame game;
            private readonly IDisposable registration;
            private nint releasedDevice;

            public DeviceStatistics(VLGame game)
            {
                this.game = game;
                registration = GraphicsDevices.Register(this);
                // Stride 4.3 doesn't read the debug layer's info queue (4.4 does, see RenderContext): the stats do, and it has to keep the errors
                // of a whole patch until then.
                // The game creates its device after Initialize, and may create it again.
                game.GraphicsDeviceManager.DeviceCreated += (_, _) => KeepDebugMessages(game.GraphicsDeviceManager.GraphicsDevice);
            }

            // The game's own GraphicsDevice is set only after DeviceCreated
            private static void KeepDebugMessages(GraphicsDevice device)
            {
                if (VL.Stride.Graphics.NativeInterop.TryGetNativeDevicePointer(device, GraphicsDeviceType.Direct3D11, out var nativeDevice))
                    VL.Skia.Egl.D3D11Diagnostics.KeepDebugMessages(nativeDevice);
            }

            public string Name => "Stride";

            // Created where the game runs: Stride 4.4 reads the messages of the debug layer at the end of each of its frames, so the stats read
            // them there, between frames. With Stride 4.3, which doesn't read them, that costs only the hop.
            public SynchronizationContext RenderContext { get; } = SynchronizationContext.Current;

            // While it is released, the device which the game held over its release
            private nint NativeDevice => releasedDevice != 0 ? releasedDevice : game.GraphicsDevice is null ? 0 : ((IGraphicsDeviceProvider)game).NativePointer;

            public GraphicsMemoryUsage QueryMemoryUsage() => NativeDevice is not 0 and var device ? VL.Skia.Egl.D3D11Diagnostics.QueryMemoryUsage(device) : null;

            public GraphicsDebugLayerReport ReportDebugLayer() => NativeDevice is not 0 and var device ? VL.Skia.Egl.D3D11Diagnostics.ReportDebugLayer(device) : null;

            public IReadOnlyDictionary<string, int> CountLiveResources()
            {
                if (releasedDevice != 0 || game.GraphicsDevice?.Resources is not { } resources)
                    return ImmutableDictionary<string, int>.Empty;
                lock (resources)
                    return resources.GroupBy(r => r.GetType().Name).ToDictionary(g => g.Key, g => g.Count());
            }

            /// <summary>
            /// Unregisters after Stride released the device: the native device, which the caller still holds, stays reachable meanwhile.
            /// </summary>
            public void Release(nint nativeDevice)
            {
                releasedDevice = nativeDevice;
                registration.Dispose();
                releasedDevice = 0;
            }
        }

        /// <summary>
        /// As per https://github.com/stride3d/stride/pull/497 this is the entry point to modify the update logic.
        /// This is the same code as in the base class except that the elapsed time is given by our clock.
        /// </summary>
        protected override void RawTickProducer()
        {
            try
            {
                var elapsedAdjustedTime = ElapsedUserTime;

                if (forceElapsedTimeToZero)
                {
                    elapsedAdjustedTime = TimeSpan.Zero;
                    forceElapsedTimeToZero = false;
                }

                if (elapsedAdjustedTime > maximumElapsedTime)
                {
                    elapsedAdjustedTime = maximumElapsedTime;
                }

                bool drawFrame = true;
                int updateCount = 1;
                var singleFrameElapsedTime = elapsedAdjustedTime;
                var drawLag = 0L;

                if (/*suppressDraw || */Window.IsMinimized && DrawWhileMinimized == false)
                {
                    drawFrame = false;
                    //suppressDraw = false;
                }

                if (IsFixedTimeStep)
                {
                    // If the rounded TargetElapsedTime is equivalent to current ElapsedAdjustedTime
                    // then make ElapsedAdjustedTime = TargetElapsedTime. We take the same internal rules as XNA
                    if (Math.Abs(elapsedAdjustedTime.Ticks - TargetElapsedTime.Ticks) < (TargetElapsedTime.Ticks >> 6))
                    {
                        elapsedAdjustedTime = TargetElapsedTime;
                    }

                    // Update the accumulated time
                    accumulatedElapsedGameTime += elapsedAdjustedTime;

                    // Calculate the number of update to issue
                    if (ForceOneUpdatePerDraw)
                    {
                        updateCount = 1;
                    }
                    else
                    {
                        updateCount = (int)(accumulatedElapsedGameTime.Ticks / TargetElapsedTime.Ticks);
                    }

                    if (IsDrawDesynchronized)
                    {
                        drawLag = accumulatedElapsedGameTime.Ticks % TargetElapsedTime.Ticks;
                    }
                    else if (updateCount == 0)
                    {
                        drawFrame = false;
                        // If there is no need for update, then exit
                        return;
                    }

                    // We are going to call Update updateCount times, so we can subtract this from accumulated elapsed game time
                    accumulatedElapsedGameTime = new TimeSpan(accumulatedElapsedGameTime.Ticks - (updateCount * TargetElapsedTime.Ticks));
                    singleFrameElapsedTime = TargetElapsedTime;
                }

                RawTick(singleFrameElapsedTime, updateCount, drawLag / (float)TargetElapsedTime.Ticks, drawFrame);
            }
            catch (Exception ex)
            {
                Log.Error("Unexpected exception", ex);
                throw;
            }
        }

        protected override void Update(GameTime gameTime)
        {
            // Ensure all the paths referenced by VL are visible to the effect system
            UpdateShaderPaths(NodeFactoryRegistry);

            if (CaptureFrame)
            {
                CaptureFrame = false;
                RenderDocConnector.RenderDocManager?.StartFrameCapture(GraphicsDevice, IntPtr.Zero);
                captureInProgress = true;
            }

            base.Update(gameTime);
        }

        protected override void Draw(GameTime gameTime)
        {
            DrawStarted?.Invoke(this, EventArgs.Empty);
            base.Draw(gameTime);
            DrawEnded?.Invoke(this, EventArgs.Empty);  // NEW: Signal that rendering is complete
        }

        protected override void EndDraw(bool present)
        {
            try
            {
                foreach (var r in PendingPresentCalls)
                    r.Present();

                base.EndDraw(present: PendingPresentCalls.Count == 0 /* Do present if no one else did to ensure command queue gets flushed */);
            }
            finally
            {
                PendingPresentCalls.Clear();

                if (captureInProgress)
                {
                    captureInProgress = false;
                    RenderDocConnector.RenderDocManager?.EndFrameCapture(GraphicsDevice, IntPtr.Zero);
                }
            }
        }

        void UpdateShaderPaths(NodeFactoryRegistry nodeFactoryRegistry)
        {
            if (!knownPaths.SequenceEqual(nodeFactoryRegistry.Paths))
            {
                knownPaths = nodeFactoryRegistry.Paths.ToImmutableArray();

                foreach (var path in nodeFactoryRegistry.Paths)
                    if (Directory.Exists(Path.Combine(path, "shaders")))
                        EffectSystem.EnsurePathIsVisible(path);
            }
        }
        private ImmutableArray<string> knownPaths = ImmutableArray<string>.Empty;
    }
}