#nullable enable
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Graphics;
using System;
using VL.Core;
using VL.Lang;
using Buffer = Stride.Graphics.Buffer;

namespace VL.Stride.Graphics
{
    /// <summary>
    /// The count of an append or counter buffer: a RWStructuredBuffer&lt;uint&gt; of one element, attached to the buffer it
    /// counts and destroyed with it. SDSL has no hidden buffer counters (SDSL0180); shaders change this count through the
    /// BufferCounter shader. Only buffers made as StructuredAppendBuffer or StructuredCounterBuffer have one, and it is created
    /// when it is first asked for. Indirect dispatchers and draws read it through their Counted Buffer input.
    /// </summary>
    public static class BufferCounter
    {
        private static readonly PropertyKey<Counter> CounterKey = new(nameof(CounterKey), typeof(BufferCounter));

        /// <summary>
        /// What a node says about a buffer without count on one of its inputs.
        /// </summary>
        internal const string MissingCounterMessage = $"The buffer has no count. Only buffers made as {nameof(StructuredBufferType.StructuredAppendBuffer)} or {nameof(StructuredBufferType.StructuredCounterBuffer)} have one.";

        /// <summary>
        /// The count of the buffer, created at 0 on the first call; null for a buffer not made as an append or counter buffer.
        /// </summary>
        public static Buffer? GetCounter(this Buffer buffer) => buffer.Tags.Get(CounterKey)?.Buffer;

        /// <summary>
        /// Whether the buffer has a count, without creating it: not a disposed buffer, whose count went with it.
        /// </summary>
        internal static bool HasCounter(this Buffer buffer) => buffer.Tags.Get(CounterKey) is { IsDisposed: false };

        /// <summary>
        /// Sets the count (0: empty) on the GPU timeline.
        /// </summary>
        /// <param name="commandList">The command list.</param>
        /// <param name="buffer">An append or counter buffer.</param>
        /// <param name="value">The count to set.</param>
        public static void ResetCounter(this CommandList commandList, Buffer buffer, uint value = 0)
        {
            commandList.ClearReadWrite(GetCounterOrThrow(buffer), new UInt4(value));
        }

        /// <summary>
        /// Copies the count into a slot of another buffer, such as an args buffer.
        /// </summary>
        /// <param name="commandList">The command list.</param>
        /// <param name="buffer">An append or counter buffer.</param>
        /// <param name="destination">The buffer to copy the count into.</param>
        /// <param name="destinationOffsetInBytes">The offset in bytes of the slot in the destination buffer.</param>
        public static void CopyCounter(this CommandList commandList, Buffer buffer, Buffer destination, int destinationOffsetInBytes)
        {
            var region = new ResourceRegion(0, 0, 0, sizeof(uint), 1, 1);
            commandList.CopyRegion(GetCounterOrThrow(buffer), 0, region, destination, 0, destinationOffsetInBytes);
        }

        /// <summary>
        /// Marks a buffer that BufferExtensions.New made as an append or counter buffer: its count is created on the first
        /// <see cref="GetCounter"/> and destroyed with the buffer.
        /// </summary>
        internal static void MarkCounted(Buffer buffer)
        {
            var counter = new Counter(buffer.GraphicsDevice);
            buffer.Tags.Set(CounterKey, counter);
            buffer.Destroyed += (_, _) => counter.Dispose();
        }

        /// <summary>
        /// Lets a view of a buffer share the count of the buffer, which outlives the view.
        /// </summary>
        internal static void ShareCounter(Buffer buffer, Buffer view)
        {
            var counter = buffer.Tags.Get(CounterKey);
            if (counter != null)
                view.Tags.Set(CounterKey, counter);
        }

        private static Buffer GetCounterOrThrow(Buffer buffer)
        {
            var counter = buffer.Tags.Get(CounterKey);
            if (counter is { IsDisposed: true })
                throw new ObjectDisposedException(nameof(buffer), "The buffer was disposed, and its count with it.");
            return counter?.Buffer ?? throw new ArgumentException(MissingCounterMessage, nameof(buffer));
        }

        private sealed class Counter(GraphicsDevice device) : IDisposable
        {
            private Buffer? buffer;
            private bool disposed;

            public bool IsDisposed => disposed;

            public Buffer? Buffer
            {
                get
                {
                    if (buffer is null && !disposed)
                        buffer = global::Stride.Graphics.Buffer.Structured.New(device, [0u], unorderedAccess: true);
                    return buffer;
                }
            }

            public void Dispose()
            {
                disposed = true;
                buffer?.Dispose();
                buffer = null;
            }
        }
    }

    /// <summary>
    /// A warning on a node while the buffer on one of its inputs has no count. The node skips what needs the count meanwhile.
    /// </summary>
    sealed class MissingCounterWarning(NodeContext nodeContext, string pinName) : IDisposable
    {
        private IDisposable? message;

        /// <summary>
        /// Shows the warning while <paramref name="buffer"/> is a buffer without count, removes it otherwise.
        /// </summary>
        public void Update(Buffer? buffer)
        {
            var missing = buffer != null && !buffer.HasCounter();
            if (missing == message is not null)
                return;

            message?.Dispose();
            message = missing ? nodeContext.AddPersistentMessage(MessageSeverity.Warning, $"{pinName}: {BufferCounter.MissingCounterMessage}") : null;
        }

        public void Dispose()
        {
            message?.Dispose();
            message = null;
        }
    }
}
