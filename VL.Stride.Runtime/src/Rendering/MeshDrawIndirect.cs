// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net) and Silicon Studio Corp. (https://www.siliconstudio.co.jp)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

using System;
using Stride.Core;
using Stride.Graphics;
using Stride.Rendering;
using VL.Stride.Graphics;
using Buffer = Stride.Graphics.Buffer;

namespace VL.Stride.Rendering
{
    /// <summary>
    /// The slot of the draw args the count of a counted buffer goes into.
    /// </summary>
    public enum CountSlot
    {
        /// <summary>The instance count: each element of the counted buffer is an instance.</summary>
        Instances,
        /// <summary>The vertex count, or the index count of an indexed draw: each element is a vertex or an index.</summary>
        Vertices,
    }

    // Need to add support for fields in auto data converter
    [DataContract]
    public class MeshDrawIndirect : MeshDraw, IDisposable
    {
        private Buffer countedDrawArgs;
        private readonly uint[] knownArgs = new uint[5];

        public MeshDrawIndirect() :base() {}

        public new PrimitiveType PrimitiveType
        {
            get => base.PrimitiveType;
            set => base.PrimitiveType = value;
        }

        public new int DrawCount
        {
            get => base.DrawCount;
            set => base.DrawCount = value;
        }

        public new int StartLocation
        {
            get => base.StartLocation;
            set => base.StartLocation = value;
        }

        public new VertexBufferBinding[] VertexBuffers
        {
            get => base.VertexBuffers;
            set => base.VertexBuffers = value;
        }

        public new IndexBufferBinding IndexBuffer
        {
            get => base.IndexBuffer;
            set => base.IndexBuffer = value;
        }

        /// <summary>
        /// The args of the draw, when they come from elsewhere. Not used while <see cref="CountedBuffer"/> is set.
        /// </summary>
        public Buffer DrawArgs;

        /// <summary>
        /// An append or counter buffer: the draw takes its count for the <see cref="CountSlot"/> and <see cref="DrawCount"/>
        /// and the instance count of the draw for the other slot, in args it owns.
        /// </summary>
        [DataMemberIgnore]
        public Buffer CountedBuffer;

        /// <summary>
        /// The slot of the draw args the count of <see cref="CountedBuffer"/> goes into.
        /// </summary>
        [DataMemberIgnore]
        public CountSlot CountSlot;

        bool drawAuto = false;
        public bool DrawAuto
        {
            get => drawAuto;
            set => drawAuto = value;
        }

        /// <summary>
        /// False while <see cref="CountedBuffer"/> is a buffer without count: there is nothing to draw.
        /// </summary>
        internal bool CanDraw => CountedBuffer is null || CountedBuffer.HasCounter();

        /// <summary>
        /// The args of an indirect draw: those derived from the count of <see cref="CountedBuffer"/>, else <see cref="DrawArgs"/>.
        /// </summary>
        internal Buffer GetDrawArgs(CommandList commandList, int instanceCount)
        {
            if (CountedBuffer is null)
                return DrawArgs;

            // VertexCount or IndexCount, InstanceCount, StartVertex or StartIndex, (BaseVertex), StartInstance
            var indexed = IndexBuffer != null;
            var argCount = indexed ? 5 : 4;
            if (countedDrawArgs is null || countedDrawArgs.SizeInBytes != argCount * sizeof(uint))
            {
                countedDrawArgs?.Dispose();
                countedDrawArgs = Buffer.Argument.New(commandList.GraphicsDevice, argCount * sizeof(uint), unorderedAccess: false);
                Array.Fill(knownArgs, uint.MaxValue);
            }

            Span<uint> args = [(uint)DrawCount, (uint)Math.Max(instanceCount, 1), (uint)StartLocation, 0, 0];
            args = args[..argCount];
            if (!args.SequenceEqual(knownArgs.AsSpan(0, argCount)))
            {
                args.CopyTo(knownArgs);
                countedDrawArgs.SetData(commandList, (ReadOnlySpan<uint>)args);
            }

            var slot = CountSlot == CountSlot.Instances ? 1 : 0;
            commandList.CopyCounter(CountedBuffer, countedDrawArgs, slot * sizeof(uint));
            return countedDrawArgs;
        }

        /// <summary>
        /// Releases the args this draw owns for its counted buffer.
        /// </summary>
        public void Dispose()
        {
            countedDrawArgs?.Dispose();
            countedDrawArgs = null;
        }
    }
}