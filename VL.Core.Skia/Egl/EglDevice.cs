#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using VL.Core.Diagnostics;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using EGLDeviceEXT = System.IntPtr;
using static VL.Skia.Egl.NativeEgl;
using VL.Core;
using VL.Lib.Basics.Video;
using Microsoft.Extensions.Logging;
using System.Threading;
using Microsoft.Extensions.Options;
using VL.Core.Skia.Egl;

namespace VL.Skia.Egl
{
    sealed class EglDeviceProvider : IDisposable
    {
        private readonly IGraphicsDeviceProvider? graphicsDeviceProvider;
        private readonly ILogger? logger;
        private EglDeviceOptions options;
        private readonly IDisposable? optionsSubscription;
        private EglDevice? device;
        private bool recreateDevice;

        public EglDeviceProvider(IGraphicsDeviceProvider? graphicsDeviceProvider = null, ILogger? logger = null, IOptionsMonitor<EglDeviceOptions>? optionsMonitor = null)
        {
            this.graphicsDeviceProvider = graphicsDeviceProvider;
            this.logger = logger;
            this.options = optionsMonitor?.CurrentValue ?? EglDeviceOptions.Default;
            optionsSubscription = optionsMonitor?.OnChange(o =>
            {
                recreateDevice = o != options;
                options = o;
            });
        }

        public EglDevice GetDevice()
        {
            if (device != null && (recreateDevice || device.IsLost))
            {
                recreateDevice = false;
                device.Dispose();
                device = null;
            }

            return device ??= CreateDevice();
        }

        public void Dispose()
        {
            optionsSubscription?.Dispose();
            device?.Dispose();
            device = null;
        }

        private EglDevice CreateDevice()
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            {
                EglDevice device;
                // TODO: Hmm, because of extensions assemblies being part of service scope we always create a Stride game this way - ideas?
                if (graphicsDeviceProvider?.Type == GraphicsDeviceType.Direct3D11)
                {
                    logger?.LogInformation("Using existing D3D11 device for ANGLE on thread {threadName}", GetThreadName());
                    device = EglDevice.FromD3D11(graphicsDeviceProvider.NativePointer, graphicsDeviceProvider.UseLinearColorspace);
                }
                else
                {
                    logger?.LogInformation("Creating new D3D11 {deviceType} device for ANGLE on thread {threadName}", options.UseWarpDevice ? "WARP" : "hardware",  GetThreadName());
                    device = EglDevice.NewD3D11(options);
                }
                return device;
            }
            else
            {
                throw new NotImplementedException();
            }

            static string GetThreadName() => Thread.CurrentThread.Name ?? Thread.CurrentThread.ManagedThreadId.ToString();
        }
    }

    public unsafe sealed class EglDevice : EglResource
    {
        public static EglDevice FromD3D11(IntPtr d3dDevice, bool useLinearColorSpace = false)
        {
            var angleDevice = eglCreateDeviceANGLE(EGL_D3D11_DEVICE_ANGLE, d3dDevice, null);
            if (angleDevice == default)
                throw new EglException("Failed to create EGL device");
            return new EglDevice(angleDevice, (ID3D11Device*)d3dDevice, useLinearColorSpace: useLinearColorSpace);
        }

        [SupportedOSPlatform("windows6.1")]
        public static unsafe EglDevice NewD3D11() => NewD3D11(EglDeviceOptions.Default);

        [SupportedOSPlatform("windows6.1")]
        public static unsafe EglDevice NewD3D11(EglDeviceOptions options)
        {
            D3D_FEATURE_LEVEL featureLevels = D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1;
            D3D_FEATURE_LEVEL featureLevel = default;
            D3D11_CREATE_DEVICE_FLAG flags = default;

            if (Array.Exists(Environment.GetCommandLineArgs(), argument => argument == "--debug-gpu"))
                flags |= D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_DEBUG;

            ID3D11Device* device = null;
            ID3D11DeviceContext* deviceContext = null;

            var deviceTypes = new D3D_DRIVER_TYPE[]
            {
                options.UseWarpDevice ? D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP : D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE
            };
            foreach (var driverType in deviceTypes)
            {
                Windows.Win32.PInvoke.D3D11CreateDevice(null, driverType, default, flags, &featureLevels, 1, 7, &device, &featureLevel, &deviceContext);
                if (device is null)
                    Windows.Win32.PInvoke.D3D11CreateDevice(null, driverType, default, flags, default, 0, 7, &device, &featureLevel, &deviceContext);
                if (device is not null)
                    break;
            }

            if (device is null)
                throw new Exception("Failed to create D3D11 device");
            D3D11Diagnostics.KeepDebugMessages((nint)device);

            try
            {
                var angleDevice = eglCreateDeviceANGLE(EGL_D3D11_DEVICE_ANGLE, (nint)device, null);
                if (angleDevice == default)
                    throw new EglException("Failed to create EGL device");

                var eglDevice = new EglDevice(angleDevice, device);
                // A device of its own (not one of a renderer like Stride's): for the stats of vvvv's automation mode
                eglDevice.statistics = GraphicsDevices.Register(new DeviceStatistics((nint)device));
                return eglDevice;
            }
            finally
            {
                deviceContext->Release();
                device->Release();
            }
        }

        private readonly ID3D11Device* d3d11Device;

        private EglDevice(EGLDeviceEXT angleDevice, ID3D11Device* d3d11Device, nint contextState = default, bool useLinearColorSpace = false)
            : base(angleDevice)
        {
            ContextState = contextState;
            UseLinearColorspace = useLinearColorSpace;
            this.d3d11Device = d3d11Device;
        }

        public nint ContextState { get; }

        public bool UseLinearColorspace { get; }

        public bool IsLost
        {
            get
            {
                if (IsClosed)
                    return true;
                if (OperatingSystem.IsWindowsVersionAtLeast(6, 1) && !d3d11Device->GetDeviceRemovedReason().Succeeded)
                    return true;
                return false;
            }
        }

        internal ID3D11Device* D3D11Device => d3d11Device;

        private IDisposable? statistics;

        protected override bool ReleaseHandle()
        {
            statistics?.Dispose();
            return eglReleaseDeviceANGLE(handle);
        }

        /// <summary>
        /// The D3D11 device ANGLE draws Skia with, when it is one of its own. ANGLE keeps no list of its resources: the D3D11 debug layer
        /// reports them.
        /// </summary>
        private sealed class DeviceStatistics(nint device) : IGraphicsDeviceStatistics
        {
            public string Name => "Skia (ANGLE)";

            public IReadOnlyDictionary<string, int> CountLiveResources() => System.Collections.Immutable.ImmutableDictionary<string, int>.Empty;

            public GraphicsMemoryUsage? QueryMemoryUsage() => D3D11Diagnostics.QueryMemoryUsage(device);

            public GraphicsDebugLayerReport? ReportDebugLayer() => D3D11Diagnostics.ReportDebugLayer(device);
        }

        // Helpful To debug memory leaks
        /*
        public int InternalRefCount
        {
            get
            {
                if (nativeDevice.HasValue)
                {
                    Marshal.AddRef(nativeDevice.Value);
                    return Marshal.Release(nativeDevice.Value);
                }
                return -1;
            }
        }
        */
    }
}
