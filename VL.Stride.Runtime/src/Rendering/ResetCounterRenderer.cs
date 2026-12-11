#nullable enable
using Stride.Rendering;
using System;
using VL.Core;
using VL.Model;
using System.ComponentModel;
using VL.Stride.Graphics;
using VL.Stride.Rendering;
using Buffer = Stride.Graphics.Buffer;

[assembly: ImportType(typeof(ResetCounterRenderer))]

namespace VL.Stride.Rendering
{
    /// <summary>
    /// Sets the count of an append or counter buffer, for example to 0 before a pass appends to the buffer
    /// </summary>
    [ProcessNode(Category = "Stride.Rendering.Advanced", FragmentSelection = FragmentSelection.Explicit)]
    public sealed class ResetCounterRenderer : IGraphicsRendererBase, IDisposable
    {
        private readonly MissingCounterWarning missingCounterWarning;
        private Buffer? buffer;
        private uint value;
        private bool apply;

        [Fragment]
        public ResetCounterRenderer([Pin(Visibility = PinVisibility.Hidden)] NodeContext nodeContext)
        {
            missingCounterWarning = new(nodeContext, "Buffer");
        }

        /// <param name="buffer">The append or counter buffer whose count gets set.</param>
        /// <param name="value">The count to set: 0 empties the buffer.</param>
        /// <param name="apply">Whether the renderer sets the count when it draws.</param>
        /// <returns>The renderer.</returns>
        [Fragment]
        [return: Pin(Name = "Output")]
        public IGraphicsRendererBase Update(Buffer? buffer, uint value, [DefaultValue(true)] bool apply)
        {
            this.buffer = buffer;
            this.value = value;
            this.apply = apply;
            missingCounterWarning.Update(buffer);
            return this;
        }

        void IGraphicsRendererBase.Draw(RenderDrawContext context)
        {
            if (apply && buffer != null && buffer.HasCounter())
                context.CommandList.ResetCounter(buffer, value);
        }

        public void Dispose() => missingCounterWarning.Dispose();
    }
}
