#nullable enable
using Stride.Rendering;
using VL.Stride.Rendering;
using Buffer = Stride.Graphics.Buffer;

[assembly: ImportType(typeof(CopyCounterRenderer))]

namespace VL.Stride.Rendering
{
    /// <summary>
    /// Copies the counter value of a CounterBuffer or AppendBuffer into an ArgsBuffer
    /// </summary>
    [ProcessNode(Category = "Stride.Rendering.Advanced", FragmentSelection = FragmentSelection.Explicit, HasStateOutput = true)]
    public sealed class CopyCounterRenderer : IGraphicsRendererBase
    {
        private IGraphicsRendererBase? input;
        private Buffer? source;
        private Buffer? destination;
        private int destinationOffsetInBytes;

        [Fragment]
        public CopyCounterRenderer()
        {
        }

        /// <param name="input">An optional renderer that gets called just before the copy. Can be used to copy the counter right after a specific compute dispatch.</param>
        /// <param name="source">The buffer whose counter gets copied.</param>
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
            sourceOutput = source;
            destinationOutput = destination;
        }

        void IGraphicsRendererBase.Draw(RenderDrawContext context)
        {
            input?.Draw(context);

            if (source != null && destination != null)
                context.CommandList.CopyCount(source, destination, destinationOffsetInBytes);
        }
    }
}
