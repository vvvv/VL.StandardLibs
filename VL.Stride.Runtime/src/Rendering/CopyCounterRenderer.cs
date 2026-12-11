#nullable enable
using Stride.Rendering;
using System;
using VL.Core;
using VL.Model;
using VL.Stride.Graphics;
using VL.Stride.Rendering;
using Buffer = Stride.Graphics.Buffer;

[assembly: ImportType(typeof(CopyCounterRenderer))]

namespace VL.Stride.Rendering
{
    /// <summary>
    /// Copies the count of an append or counter buffer into a slot of another buffer, such as an args buffer
    /// </summary>
    /// <remarks>
    /// For manual args. IndirectDispatcher, CustomComputeDispatcher and DynamicBufferMesh derive their args from the count of
    /// the buffer on their Counted Buffer input by themselves.
    /// </remarks>
    [ProcessNode(Category = "Stride.Rendering.Advanced", FragmentSelection = FragmentSelection.Explicit, HasStateOutput = true)]
    public sealed class CopyCounterRenderer : IGraphicsRendererBase, IDisposable
    {
        private readonly MissingCounterWarning missingCounterWarning;
        private IGraphicsRendererBase? input;
        private Buffer? source;
        private Buffer? destination;
        private int destinationOffsetInBytes;

        [Fragment]
        public CopyCounterRenderer([Pin(Visibility = PinVisibility.Hidden)] NodeContext nodeContext)
        {
            missingCounterWarning = new(nodeContext, "Source");
        }

        /// <param name="input">An optional renderer that gets called just before the copy. Can be used to copy the count right after a specific compute dispatch.</param>
        /// <param name="source">The append or counter buffer whose count gets copied.</param>
        /// <param name="destination">The buffer the counter gets copied into, for example an args buffer.</param>
        /// <param name="destinationOffsetInBytes">The offset in bytes into the destination buffer.</param>
        /// <param name="sourceOutput">The source buffer.</param>
        /// <param name="destinationOutput">The destination buffer.</param>
        [Fragment]
        public void Update(
            IGraphicsRendererBase? input,
            Buffer? source,
            Buffer? destination,
            int destinationOffsetInBytes,
            [Pin(Name = "Source")] out Buffer? sourceOutput,
            [Pin(Name = "Destination")] out Buffer? destinationOutput)
        {
            this.input = input;
            this.source = source;
            this.destination = destination;
            this.destinationOffsetInBytes = destinationOffsetInBytes;
            missingCounterWarning.Update(source);
            sourceOutput = source;
            destinationOutput = destination;
        }

        void IGraphicsRendererBase.Draw(RenderDrawContext context)
        {
            input?.Draw(context);

            if (source != null && source.HasCounter() && destination != null)
                context.CommandList.CopyCounter(source, destination, destinationOffsetInBytes);
        }

        public void Dispose() => missingCounterWarning.Dispose();
    }
}
