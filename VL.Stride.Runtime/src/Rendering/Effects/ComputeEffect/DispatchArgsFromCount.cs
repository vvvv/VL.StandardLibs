#nullable enable
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.ComputeEffect;
using System;
using VL.Stride.Graphics;
using Buffer = Stride.Graphics.Buffer;

namespace VL.Stride.Rendering.ComputeEffect
{
    /// <summary>
    /// The args of an indirect dispatch derived from the count of a buffer: a compute pass of its own (CalcDispatchArgs) writes
    /// the number of thread groups that cover the count into an args buffer this class owns. Run it before the effect that
    /// dispatches with the args is bound.
    /// </summary>
    sealed class DispatchArgsFromCount : IDisposable
    {
        private static readonly ObjectParameterKey<Buffer> CountKey = new ObjectParameterKey<Buffer>("CalcDispatchArgs_ComputeFX.Count");
        private static readonly ObjectParameterKey<Buffer> ArgsKey = new ObjectParameterKey<Buffer>("CalcDispatchArgs_ComputeFX.Args");
        private static readonly ValueParameterKey<uint> ThreadGroupSizeKey = new ValueParameterKey<uint>("CalcDispatchArgs_ComputeFX.ThreadGroupSize");

        private ComputeEffectShader? effect;
        private Buffer? args;

        /// <summary>
        /// The args buffer: thread groups X, Y and Z.
        /// </summary>
        public Buffer? Args => args;

        /// <summary>
        /// Writes the number of thread groups of <paramref name="threadGroupSize"/> threads that cover the count of
        /// <paramref name="countedBuffer"/> into <see cref="Args"/>.
        /// </summary>
        /// <returns>False if the buffer has no count: there are no args to dispatch with.</returns>
        public bool Update(RenderDrawContext context, Buffer countedBuffer, int threadGroupSize)
        {
            var counter = countedBuffer.GetCounter();
            if (counter is null)
                return false;

            args ??= Buffer.Argument.New(context.GraphicsDevice, 3 * sizeof(uint), unorderedAccess: true);
            effect ??= new ComputeEffectShader(context.RenderContext) { ShaderSourceName = "CalcDispatchArgs_ComputeFX" };

            effect.Parameters.Set(CountKey, counter);
            effect.Parameters.Set(ArgsKey, args);
            effect.Parameters.Set(ThreadGroupSizeKey, (uint)Math.Max(threadGroupSize, 1));
            effect.Draw(context);

            // The pass leaves the args bound for writing; an indirect dispatch reads them
            context.CommandList.ResourceBarrierTransition(args, BarrierLayout.IndirectArgument);
            return true;
        }

        public void Dispose()
        {
            effect?.Dispose();
            args?.Dispose();
        }
    }
}