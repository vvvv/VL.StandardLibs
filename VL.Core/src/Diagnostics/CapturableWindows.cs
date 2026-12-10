#nullable enable
using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

namespace VL.Core.Diagnostics
{
    /// <summary>
    /// A window of a running patch which can hand out its picture without the screen, so also when it is covered or the display is off.
    /// vvvv's automation mode takes the screenshots of the render windows with it. Renderers register theirs with
    /// <see cref="CapturableWindows.Register"/>.
    /// </summary>
    public interface ICapturableWindow
    {
        /// <summary>
        /// The title of the window, which names its screenshot. Read on any thread.
        /// </summary>
        string Title { get; }

        /// <summary>
        /// The picture of the window as a PNG: its current frame, drawn again or read back. Null when it has nothing to show yet. Called on
        /// any thread; the window switches to its own.
        /// </summary>
        Task<byte[]?> CapturePngAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// The windows of the running patches which can hand out their picture (<see cref="ICapturableWindow"/>).
    /// </summary>
    public static class CapturableWindows
    {
        private static ImmutableList<ICapturableWindow> windows = ImmutableList<ICapturableWindow>.Empty;

        /// <summary>
        /// Registers the window until the returned object is disposed.
        /// </summary>
        public static IDisposable Register(ICapturableWindow window)
        {
            ImmutableInterlocked.Update(ref windows, (list, w) => list.Add(w), window);
            return new Registration(window);
        }

        /// <summary>
        /// The registered windows, in the order they were registered.
        /// </summary>
        public static ImmutableArray<ICapturableWindow> All => [.. windows];

        private sealed class Registration(ICapturableWindow window) : IDisposable
        {
            public void Dispose() => ImmutableInterlocked.Update(ref windows, (list, w) => list.Remove(w), window);
        }
    }
}
