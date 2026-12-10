#nullable enable
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VL.Core.Diagnostics
{
    /// <summary>
    /// A graphics device of vvvv or of a running patch which can say what lives on it. vvvv's automation mode reports it after each patch,
    /// to find what a patch leaves behind on the GPU. Renderers register theirs with <see cref="GraphicsDevices.Register"/>.
    /// </summary>
    public interface IGraphicsDeviceStatistics
    {
        /// <summary>
        /// What the device is, for example "Stride" or "Skia (ANGLE)".
        /// </summary>
        string Name { get; }

        /// <summary>
        /// The live resources of the device by type, as the device's own bookkeeping counts them (empty if it has none). Called on any thread.
        /// </summary>
        IReadOnlyDictionary<string, int> CountLiveResources();

        /// <summary>
        /// The video memory the process uses on the adapter of the device; null if the device can't say.
        /// </summary>
        GraphicsMemoryUsage? QueryMemoryUsage();

        /// <summary>
        /// What the debug layer of the device says now: its live objects and its errors since the previous report. Null when the device
        /// has no debug layer (vvvv creates its devices with one when it runs with <c>--debug-gpu</c>). Called on the thread of
        /// <see cref="RenderContext"/>: see <see cref="GraphicsDevices.ReportDebugLayerAsync"/>.
        /// </summary>
        GraphicsDebugLayerReport? ReportDebugLayer();

        /// <summary>
        /// The thread the device renders on, when its renderer reads the messages of the debug layer itself: the report of the debug layer
        /// reads and clears them too, so it has to happen there, between frames (Stride 4.4 reads them at the end of each frame, and fails
        /// when they change between its calls). Null when nobody else reads them.
        /// </summary>
        SynchronizationContext? RenderContext => null;
    }

    /// <summary>
    /// The video memory a process uses on an adapter.
    /// </summary>
    /// <param name="LocalBytes">On the GPU.</param>
    /// <param name="NonLocalBytes">In system memory, which the GPU uses.</param>
    public sealed record GraphicsMemoryUsage(long LocalBytes, long NonLocalBytes);

    /// <summary>
    /// The report of the debug layer of a device.
    /// </summary>
    /// <param name="LiveObjects">The live objects by type (<c>ID3D11Texture2D</c>, ...), without those the runtime keeps for itself.</param>
    /// <param name="Errors">The messages of severity error or corruption the device logged since the previous report.</param>
    /// <param name="Report">The live-object report as the debug layer wrote it, one message per line.</param>
    public sealed partial record GraphicsDebugLayerReport(IReadOnlyDictionary<string, int> LiveObjects, IReadOnlyList<string> Errors, string Report)
    {
        /// <summary>
        /// The live objects of a report of the Direct3D debug layer by type: <c>Live ID3D11Texture2D at 0x..., Refcount: 2, IntRef: 0</c>.
        /// </summary>
        public static IReadOnlyDictionary<string, int> CountLiveObjects(IEnumerable<string> report) => report
            .Select(line => LiveObjectPattern().Match(line))
            .Where(m => m.Success)
            .GroupBy(m => m.Groups["type"].Value)
            .ToDictionary(g => g.Key, g => g.Count());

        [GeneratedRegex(@"\bLive (?<type>ID3D\w+) at\b")]
        private static partial Regex LiveObjectPattern();
    }

    /// <summary>
    /// The graphics devices which can say what lives on them (<see cref="IGraphicsDeviceStatistics"/>).
    /// </summary>
    public static class GraphicsDevices
    {
        private static ImmutableList<IGraphicsDeviceStatistics> devices = ImmutableList<IGraphicsDeviceStatistics>.Empty;

        /// <summary>
        /// Registers the device until the returned object is disposed. Dispose it right before the final release of the native device, so
        /// that <see cref="Released"/> sees what outlived the renderer on it.
        /// </summary>
        public static IDisposable Register(IGraphicsDeviceStatistics device)
        {
            ImmutableInterlocked.Update(ref devices, (list, d) => list.Add(d), device);
            return new Registration(device);
        }

        /// <summary>
        /// The registered devices, in the order they were registered.
        /// </summary>
        public static ImmutableArray<IGraphicsDeviceStatistics> All => [.. devices];

        /// <summary>
        /// Raised when the registration of a device is disposed, on the thread which disposes it, while its native device still lives:
        /// what lives on it then wasn't released by whoever used it. vvvv's automation mode takes the report of the debug layer here.
        /// </summary>
        public static event Action<IGraphicsDeviceStatistics>? Released;

        /// <summary>
        /// The report of the debug layer of the device (<see cref="IGraphicsDeviceStatistics.ReportDebugLayer"/>), taken on the thread it
        /// renders on, between frames (<see cref="IGraphicsDeviceStatistics.RenderContext"/>), or at once when it has none. The token ends the
        /// wait when that thread renders no more.
        /// </summary>
        public static Task<GraphicsDebugLayerReport?> ReportDebugLayerAsync(IGraphicsDeviceStatistics device, CancellationToken cancellationToken = default)
        {
            if (device.RenderContext is not { } context)
                return Task.FromResult(device.ReportDebugLayer());

            var report = new TaskCompletionSource<GraphicsDebugLayerReport?>(TaskCreationOptions.RunContinuationsAsynchronously);
            context.Post(_ =>
            {
                try
                {
                    report.SetResult(device.ReportDebugLayer());
                }
                catch (Exception e)
                {
                    report.SetException(e);
                }
            }, null);
            return report.Task.WaitAsync(cancellationToken);
        }

        private sealed class Registration(IGraphicsDeviceStatistics device) : IDisposable
        {
            private int disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref disposed, 1) != 0)
                    return;
                try
                {
                    // Each handler on its own: one that fails doesn't keep the others from the device, nor the device registered after its release
                    foreach (var handler in Released?.GetInvocationList() ?? [])
                    {
                        try
                        {
                            ((Action<IGraphicsDeviceStatistics>)handler)(device);
                        }
                        catch (Exception e)
                        {
                            // Into the log of the app which releases it; also on the finalizer thread, where none is current
                            AppHost.CurrentOrGlobalOrNull?.DefaultLogger.LogError(e, "A handler of GraphicsDevices.Released failed for {Device}", device.Name);
                        }
                    }
                }
                finally
                {
                    ImmutableInterlocked.Update(ref devices, (list, d) => list.Remove(d), device);
                }
            }
        }
    }
}
