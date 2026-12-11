#nullable enable
using Stride.Core.Mathematics;
using Stride.Rendering;
using System;
using VL.Core;
using VL.Stride.Graphics;
using Buffer = Stride.Graphics.Buffer;

namespace VL.Stride.Rendering.ComputeEffect
{
    /// <summary>
    /// A compute effect dispatcher doing an indirect dispatch: with the args it derives from the count of the counted buffer,
    /// or else with the given argument buffer containing the thread group count at the given byte offset.
    /// </summary>
    class IndirectComputeEffectDispatcher : IComputeEffectDispatcher, IDisposable
    {
        private readonly DispatchArgsFromCount argsFromCount = new();
        private readonly MissingCounterWarning missingCounterWarning;
        private Buffer? countedBuffer;
        private bool hasArgsFromCount;

        public IndirectComputeEffectDispatcher(NodeContext nodeContext)
        {
            missingCounterWarning = new(nodeContext, "Counted Buffer");
        }

        /// <summary>
        /// The argument buffer containing the thread group count the shader should be dispatched to. Not used while a counted buffer is connected.
        /// </summary>
        public Buffer? ArgumentBuffer { get; set; }

        /// <summary>
        /// The offset in bytes into the argument buffer.
        /// </summary>
        public int OffsetInBytes { get; set; }

        /// <summary>
        /// An append or counter buffer: the dispatch runs as many thread groups as cover its count, an empty buffer dispatches nothing.
        /// A shader dispatched this way returns early when DispatchThreadId.x is at or above the count.
        /// </summary>
        public Buffer? CountedBuffer
        {
            get => countedBuffer;
            set
            {
                countedBuffer = value;
                missingCounterWarning.Update(value);
            }
        }

        public void UpdateParameters(ParameterCollection parameters, Int3 threadGroupSize)
        {
        }

        public void PrepareDispatch(RenderDrawContext context, Int3 threadGroupSize)
        {
            hasArgsFromCount = CountedBuffer != null && argsFromCount.Update(context, CountedBuffer, threadGroupSize.X);
        }

        public void Dispatch(RenderDrawContext context)
        {
            if (CountedBuffer != null)
            {
                if (hasArgsFromCount)
                    context.CommandList.Dispatch(argsFromCount.Args!, 0);
            }
            else if (ArgumentBuffer != null)
            {
                context.CommandList.Dispatch(ArgumentBuffer, OffsetInBytes);
            }
        }

        public void Dispose()
        {
            argsFromCount.Dispose();
            missingCounterWarning.Dispose();
        }
    }
}