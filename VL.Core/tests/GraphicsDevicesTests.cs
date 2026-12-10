#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using NUnit.Framework;
using VL.Core.Diagnostics;

namespace VL.Core.Tests
{
    [TestFixture]
    public class GraphicsDevicesTests
    {
        [Test]
        public void ADeviceIsReleasedOnceWhileItIsStillRegistered()
        {
            var device = new Device();
            var registration = GraphicsDevices.Register(device);
            var released = new List<bool>();
            void OnReleased(IGraphicsDeviceStatistics d)
            {
                if (d == device)
                    released.Add(GraphicsDevices.All.Contains(device));
            }

            GraphicsDevices.Released += OnReleased;
            try
            {
                Assert.That(GraphicsDevices.All, Does.Contain(device));
                registration.Dispose();
                registration.Dispose();
            }
            finally
            {
                GraphicsDevices.Released -= OnReleased;
            }

            Assert.That(released, Is.EqualTo(new[] { true }));
            Assert.That(GraphicsDevices.All, Does.Not.Contain(device));
        }

        [Test]
        public void AHandlerWhichFailsKeepsNeitherTheOthersFromTheDeviceNorTheDeviceRegistered()
        {
            var device = new Device();
            var registration = GraphicsDevices.Register(device);
            var seen = new List<string>();
            void Failing(IGraphicsDeviceStatistics d)
            {
                if (d == device)
                    throw new InvalidOperationException("the debug layer is gone");
            }
            void Other(IGraphicsDeviceStatistics d)
            {
                if (d == device)
                    seen.Add("other");
            }

            GraphicsDevices.Released += Failing;
            GraphicsDevices.Released += Other;
            try
            {
                Assert.DoesNotThrow(registration.Dispose);
            }
            finally
            {
                GraphicsDevices.Released -= Failing;
                GraphicsDevices.Released -= Other;
            }

            Assert.That(seen, Is.EqualTo(new[] { "other" }));
            Assert.That(GraphicsDevices.All, Does.Not.Contain(device));
        }

        [Test]
        public void TheWaitForTheDebugLayerEndsWithTheToken()
        {
            // A render thread which renders no more
            var device = new Device { RenderContext = new QueuedContext() };
            using var cancellation = new CancellationTokenSource();

            var report = GraphicsDevices.ReportDebugLayerAsync(device, cancellation.Token);
            cancellation.Cancel();

            Assert.That(report.IsCanceled);
        }

        [Test]
        public void TheDebugLayerOfADeviceIsReportedOnTheThreadItRendersOn()
        {
            var renderThread = new QueuedContext();
            var device = new Device { RenderContext = renderThread };

            var report = GraphicsDevices.ReportDebugLayerAsync(device);

            // Not while the renderer may be in a frame: once its thread runs what was posted to it
            Assert.That(device.ReportedOn, Is.Null);
            Assert.That(report.IsCompleted, Is.False);
            renderThread.RunPosted();
            Assert.That(device.ReportedOn, Is.SameAs(renderThread));
            Assert.That(report.Wait(TimeSpan.FromSeconds(5)) && report.Result == Device.Report);
        }

        [Test]
        public void ADeviceWithoutARenderThreadReportsItsDebugLayerAtOnce()
        {
            var device = new Device();

            var report = GraphicsDevices.ReportDebugLayerAsync(device);

            Assert.That(report.IsCompletedSuccessfully && report.Result == Device.Report);
        }

        [Test]
        public void TheLiveObjectsOfADebugLayerReportAreCountedByType()
        {
            // As the D3D11 debug layer reports them (recorded)
            string[] report =
            [
                "Live ID3D11Device at 0x000001C2A8F1D2E8, Refcount: 3",
                "Live ID3D11Texture2D at 0x000001C2B1F0E1A0, Name: Stride Texture, Refcount: 1, IntRef: 0",
                "Live ID3D11Texture2D at 0x000001C2B1F0E5B0, Refcount: 2, IntRef: 1",
                "Live ID3D11ShaderResourceView at 0x000001C2B1F0F010, Refcount: 1, IntRef: 0",
                "Live ID3D11Buffer at 0x000001C2B1F11220, Refcount: 1, IntRef: 0",
                "D3D11 WARNING: Live Producer at 0x000001C2A8F1C0F0, Refcount: 4. [ STATE_CREATION WARNING #0: UNKNOWN]",
            ];

            Assert.That(GraphicsDebugLayerReport.CountLiveObjects(report), Is.EquivalentTo(new Dictionary<string, int>
            {
                ["ID3D11Device"] = 1,
                ["ID3D11Texture2D"] = 2,
                ["ID3D11ShaderResourceView"] = 1,
                ["ID3D11Buffer"] = 1,
            }));
        }

        private sealed class Device : IGraphicsDeviceStatistics
        {
            public static readonly GraphicsDebugLayerReport Report = new(ImmutableDictionary<string, int>.Empty, [], "");

            public string Name => "test";

            public SynchronizationContext? RenderContext { get; init; }

            /// <summary>The context which was current when the debug layer was reported.</summary>
            public SynchronizationContext? ReportedOn { get; private set; }

            public IReadOnlyDictionary<string, int> CountLiveResources() => ImmutableDictionary<string, int>.Empty;

            public GraphicsMemoryUsage? QueryMemoryUsage() => null;

            public GraphicsDebugLayerReport? ReportDebugLayer()
            {
                ReportedOn = SynchronizationContext.Current;
                return Report;
            }
        }

        /// <summary>A render thread: what is posted to it runs when the test lets it, with it as the current context.</summary>
        private sealed class QueuedContext : SynchronizationContext
        {
            private readonly Queue<(SendOrPostCallback Callback, object? State)> posted = new();

            public override void Post(SendOrPostCallback d, object? state) => posted.Enqueue((d, state));

            public void RunPosted()
            {
                var previous = Current;
                SetSynchronizationContext(this);
                try
                {
                    while (posted.TryDequeue(out var p))
                        p.Callback(p.State);
                }
                finally
                {
                    SetSynchronizationContext(previous);
                }
            }
        }
    }
}
