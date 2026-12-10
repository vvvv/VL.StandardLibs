#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using VL.Core.Diagnostics;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;

namespace VL.Skia.Egl
{
    /// <summary>
    /// What a D3D11 device says about itself, for <see cref="IGraphicsDeviceStatistics"/>: the video memory the process uses on its adapter
    /// (DXGI), and what its debug layer reports (when the device was created with one). Used for ANGLE's own devices and for Stride's.
    /// Null where there is no D3D11 (before Windows 7).
    /// </summary>
    internal static unsafe class D3D11Diagnostics
    {
        public static GraphicsMemoryUsage? QueryMemoryUsage(nint device) => OperatingSystem.IsWindowsVersionAtLeast(6, 1) ? QueryMemoryUsageOn(device) : null;

        /// <inheritdoc cref="ReportDebugLayerOn"/>
        public static GraphicsDebugLayerReport? ReportDebugLayer(nint device) => OperatingSystem.IsWindowsVersionAtLeast(6, 1) ? ReportDebugLayerOn(device) : null;

        /// <inheritdoc cref="KeepDebugMessagesOn"/>
        public static void KeepDebugMessages(nint device)
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                KeepDebugMessagesOn(device);
        }

        /// <summary>
        /// Lets the info queue of the device's debug layer keep its errors and corruption messages of a whole patch until
        /// <see cref="ReportDebugLayer"/> reads them, up to <see cref="MessageCountLimit"/>, and nothing else: by default it keeps 1024 messages
        /// and drops the oldest. A debug device
        /// reports every object it creates (info) and Stride 4.3 every hazard (warning), thousands per frame; a queue which keeps those makes
        /// each new message and the reading slow. Call it right after the device was created; nothing without a debug layer.
        /// </summary>
        [SupportedOSPlatform("windows6.1")]
        private static void KeepDebugMessagesOn(nint device)
        {
            ID3D11InfoQueue* queue = null;
            try
            {
                if (((ID3D11Device*)device)->QueryInterface(out queue).Failed)
                    return;
                var severities = stackalloc D3D11_MESSAGE_SEVERITY[] { D3D11_MESSAGE_SEVERITY.D3D11_MESSAGE_SEVERITY_CORRUPTION, D3D11_MESSAGE_SEVERITY.D3D11_MESSAGE_SEVERITY_ERROR };
                var filter = new D3D11_INFO_QUEUE_FILTER { AllowList = new D3D11_INFO_QUEUE_FILTER_DESC { NumSeverities = 2, pSeverityList = severities } };
                queue->PushStorageFilter(&filter);
                queue->SetMessageCountLimit(MessageCountLimit);
            }
            finally
            {
                if (queue != null)
                    queue->Release();
            }
        }

        /// <summary>
        /// Bounds what a queue nobody reads holds (with <c>--debug-gpu</c>, Stride 4.3 doesn't read it): a few hundred bytes a message, about
        /// 20 MB. The report says how many the queue dropped beyond it.
        /// </summary>
        private const ulong MessageCountLimit = 65_536;

        [SupportedOSPlatform("windows6.1")]
        private static GraphicsMemoryUsage? QueryMemoryUsageOn(nint device)
        {
            IDXGIDevice* dxgiDevice = null;
            IDXGIAdapter* adapter = null;
            IDXGIAdapter3* adapter3 = null;
            try
            {
                if (((ID3D11Device*)device)->QueryInterface(out dxgiDevice).Failed)
                    return null;
                dxgiDevice->GetAdapter(&adapter);
                if (adapter->QueryInterface(out adapter3).Failed)
                    return null;
                DXGI_QUERY_VIDEO_MEMORY_INFO local, nonLocal;
                adapter3->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP.DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &local);
                adapter3->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP.DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL, &nonLocal);
                return new GraphicsMemoryUsage((long)local.CurrentUsage, (long)nonLocal.CurrentUsage);
            }
            catch (COMException)
            {
                return null;
            }
            finally
            {
                if (adapter3 != null)
                    adapter3->Release();
                if (adapter != null)
                    adapter->Release();
                if (dxgiDevice != null)
                    dxgiDevice->Release();
            }
        }

        /// <summary>
        /// Asks the debug layer of the device for its live objects (<c>ReportLiveDeviceObjects</c>) and reads the messages from its info queue,
        /// not from the debugger output, then clears it. Null when the device has no debug layer. A renderer which reads the queue itself has
        /// to be between its frames, on its thread (<see cref="IGraphicsDeviceStatistics.RenderContext"/>).
        /// </summary>
        [SupportedOSPlatform("windows6.1")]
        private static GraphicsDebugLayerReport? ReportDebugLayerOn(nint device)
        {
            ID3D11Debug* debug = null;
            ID3D11InfoQueue* queue = null;
            try
            {
                if (((ID3D11Device*)device)->QueryInterface(out debug).Failed || ((ID3D11Device*)device)->QueryInterface(out queue).Failed)
                    return null;

                var dropped = queue->GetNumMessagesDiscardedByMessageCountLimit();
                var errors = ReadMessages(queue)
                    .Where(m => m.Severity is D3D11_MESSAGE_SEVERITY.D3D11_MESSAGE_SEVERITY_ERROR or D3D11_MESSAGE_SEVERITY.D3D11_MESSAGE_SEVERITY_CORRUPTION)
                    .Select(m => m.Text)
                    .ToList();
                queue->ClearStoredMessages();

                // The live objects are reported as warnings and info: the queue takes all messages while it reports them
                queue->PushEmptyStorageFilter();
                List<string> report;
                try
                {
                    debug->ReportLiveDeviceObjects(D3D11_RLDO_FLAGS.D3D11_RLDO_DETAIL | D3D11_RLDO_FLAGS.D3D11_RLDO_IGNORE_INTERNAL);
                    report = ReadMessages(queue).Select(m => m.Text).ToList();
                    queue->ClearStoredMessages();
                }
                finally
                {
                    queue->PopStorageFilter();
                }

                var dropNote = dropped > 0 ? $"The info queue dropped {dropped} messages beyond its limit of {MessageCountLimit}{Environment.NewLine}" : "";
                return new GraphicsDebugLayerReport(GraphicsDebugLayerReport.CountLiveObjects(report), errors, dropNote + string.Join(Environment.NewLine, report));
            }
            finally
            {
                if (queue != null)
                    queue->Release();
                if (debug != null)
                    debug->Release();
            }
        }

        [SupportedOSPlatform("windows6.1")]
        private static List<(D3D11_MESSAGE_SEVERITY Severity, string Text)> ReadMessages(ID3D11InfoQueue* queue)
        {
            var messages = new List<(D3D11_MESSAGE_SEVERITY, string)>();
            var count = queue->GetNumStoredMessages();
            try
            {
                for (ulong i = 0; i < count; i++)
                {
                    nuint length = 0;
                    queue->GetMessage(i, null, &length);
                    var buffer = Marshal.AllocHGlobal((nint)length);
                    try
                    {
                        var message = (D3D11_MESSAGE*)buffer;
                        queue->GetMessage(i, message, &length);
                        // The description ends with its 0
                        var text = Encoding.UTF8.GetString(message->pDescription, (int)message->DescriptionByteLength).TrimEnd('\0');
                        messages.Add((message->Severity, text));
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
            }
            catch (COMException)
            {
                // GetMessage failed: the queue was cleared meanwhile, the message is gone and with it the rest
            }
            return messages;
        }
    }
}