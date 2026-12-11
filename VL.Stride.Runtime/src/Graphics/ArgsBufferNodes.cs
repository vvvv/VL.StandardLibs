#nullable enable
using Stride.Engine;
using Stride.Graphics;
using System;
using System.ComponentModel;
using VL.Core;
using VL.Lib.Basics.Resources;
using VL.Stride.Graphics;
using Buffer = Stride.Graphics.Buffer;

[assembly: ImportType(typeof(DispatchArgsBuffer))]
[assembly: ImportType(typeof(DrawArgsBuffer))]
[assembly: ImportType(typeof(DrawArgsBufferIndexed))]
[assembly: ImportType(typeof(DynamicDrawArgsBuffer))]

namespace VL.Stride.Graphics
{
    /// <summary>
    /// An argument buffer for indirect dispatch, for manual args: CopyCounterRenderer copies the count of an append or counter buffer into it.
    /// IndirectDispatcher and CustomComputeDispatcher derive their args from the count of a buffer on their Counted Buffer input by themselves.
    /// </summary>
    /// <remarks>
    /// Contains 3 unsiged integers for ThreadGroupCountX/Y/Z, all default to 1. The CalcDispatchArgs shader fills them from a count and a thread group size.
    /// </remarks>
    [ProcessNode(Category = "Stride.Buffers.Advanced", FragmentSelection = FragmentSelection.Explicit)]
    public sealed class DispatchArgsBuffer : IDisposable
    {
        private readonly ArgsBuffer argsBuffer = new(1, 1, 1);

        [Fragment]
        public DispatchArgsBuffer()
        {
        }

        /// <param name="recreate">Recreates the buffer with its initial values.</param>
        /// <param name="hasChanged">True when the buffer got created or recreated.</param>
        /// <returns>The argument buffer.</returns>
        [Fragment]
        [return: Pin(Name = "Output")]
        public Buffer? Update(bool recreate, out bool hasChanged) => argsBuffer.Update(recreate, out hasChanged);

        public void Dispose() => argsBuffer.Dispose();
    }

    /// <summary>
    /// An argument buffer for indirect draw, for manual args: CopyCounterRenderer copies the count of an append or counter buffer into it.
    /// DynamicBufferMesh and MeshDrawIndirect derive their args from the count of a buffer on their Counted Buffer input by themselves.
    /// </summary>
    /// <remarks>
    /// Contains 4 unsiged integers, their meaning and defaults are:
    /// VertexCount = 1
    /// InstanceCount = 1
    /// StartVertexLocation = 0
    /// StartInstanceLocation = 0
    /// </remarks>
    [ProcessNode(Category = "Stride.Buffers.Advanced", FragmentSelection = FragmentSelection.Explicit)]
    public sealed class DrawArgsBuffer : IDisposable
    {
        private readonly ArgsBuffer argsBuffer = new(1, 1, 0, 0);

        [Fragment]
        public DrawArgsBuffer()
        {
        }

        /// <param name="recreate">Recreates the buffer with its initial values.</param>
        /// <param name="hasChanged">True when the buffer got created or recreated.</param>
        /// <returns>The argument buffer.</returns>
        [Fragment]
        [return: Pin(Name = "Output")]
        public Buffer? Update(bool recreate, out bool hasChanged) => argsBuffer.Update(recreate, out hasChanged);

        public void Dispose() => argsBuffer.Dispose();
    }

    /// <summary>
    /// An argument buffer for indirect indexed draw, for manual args: CopyCounterRenderer copies the count of an append or counter buffer into it.
    /// DynamicBufferMesh and MeshDrawIndirect derive their args from the count of a buffer on their Counted Buffer input by themselves.
    /// </summary>
    /// <remarks>
    /// Contains 5 unsiged integers, their meaning and defaults are:
    /// IndicesCount = 3
    /// InstanceCount = 1
    /// StartIndexLocation = 0
    /// StartVertexLocation = 0
    /// StartInstanceLocation = 0
    /// </remarks>
    [ProcessNode(Name = "DrawArgsBuffer (Indexed)", Category = "Stride.Buffers.Advanced", FragmentSelection = FragmentSelection.Explicit)]
    public sealed class DrawArgsBufferIndexed : IDisposable
    {
        private readonly ArgsBuffer argsBuffer = new(3, 1, 0, 0, 0);

        [Fragment]
        public DrawArgsBufferIndexed()
        {
        }

        /// <param name="recreate">Recreates the buffer with its initial values.</param>
        /// <param name="hasChanged">True when the buffer got created or recreated.</param>
        /// <returns>The argument buffer.</returns>
        [Fragment]
        [return: Pin(Name = "Output")]
        public Buffer? Update(bool recreate, out bool hasChanged) => argsBuffer.Update(recreate, out hasChanged);

        public void Dispose() => argsBuffer.Dispose();
    }

    /// <summary>
    /// An argument buffer for indirect indexed draw, for manual args: CopyCounterRenderer copies the count of an append or counter buffer into it.
    /// DynamicBufferMesh and MeshDrawIndirect derive their args from the count of a buffer on their Counted Buffer input by themselves.
    /// </summary>
    /// <remarks>
    /// Contains 5 unsiged integers, their meaning and defaults are:
    /// IndicesCount = 3
    /// InstanceCount = 1
    /// StartIndexLocation = 0
    /// StartVertexLocation = 0
    /// StartInstanceLocation = 0
    /// </remarks>
    [ProcessNode(Category = "Stride.Buffers", FragmentSelection = FragmentSelection.Explicit)]
    public sealed class DynamicDrawArgsBuffer : IDisposable
    {
        private readonly ArgsBuffer argsBuffer = new(3, 1, 0, 0, 0);
        private readonly int[] args = new int[5];

        [Fragment]
        public DynamicDrawArgsBuffer()
        {
        }

        /// <param name="indicesCount">The number of indices to draw per instance.</param>
        /// <param name="instanceCount">The number of instances to draw.</param>
        /// <param name="startIndexLocation">The location of the first index.</param>
        /// <param name="startVertexLocation">The value added to each index before reading a vertex.</param>
        /// <param name="startInstanceLocation">The value added to each index before reading per-instance data.</param>
        /// <param name="recreate">Recreates the buffer.</param>
        /// <param name="hasChanged">True when the buffer got created or recreated.</param>
        /// <returns>The argument buffer.</returns>
        [Fragment]
        [return: Pin(Name = "Output")]
        public Buffer? Update(
            [Pin(Name = "IndicesCount"), DefaultValue(3)] int indicesCount,
            [Pin(Name = "InstanceCount"), DefaultValue(1)] int instanceCount,
            [Pin(Name = "StartIndexLocation")] int startIndexLocation,
            [Pin(Name = "StartVertexLocation")] int startVertexLocation,
            [Pin(Name = "StartInstanceLocation")] int startInstanceLocation,
            bool recreate,
            out bool hasChanged)
        {
            var buffer = argsBuffer.Update(recreate, out hasChanged);
            if (buffer is null)
                return null;

            ReadOnlySpan<int> values = [indicesCount, instanceCount, startIndexLocation, startVertexLocation, startInstanceLocation];
            if (hasChanged || !values.SequenceEqual(args))
            {
                values.CopyTo(args);
                buffer.SetData(argsBuffer.Game.GraphicsContext.CommandList, values);
            }
            return buffer;
        }

        public void Dispose() => argsBuffer.Dispose();
    }

    /// <summary>
    /// An argument buffer for indirect dispatches and draws: a raw buffer of unsigned integers, created with its initial values
    /// on the first update and recreated on request.
    /// </summary>
    sealed class ArgsBuffer : IDisposable
    {
        private const BufferFlags Flags = BufferFlags.ShaderResource | BufferFlags.UnorderedAccess | BufferFlags.RawBuffer | BufferFlags.ArgumentBuffer;

        private readonly IResourceHandle<Game> gameHandle = AppHost.Current.Services.GetGameHandle();
        private readonly uint[] initialValues;
        private Buffer? buffer;
        private bool created;

        public ArgsBuffer(params uint[] initialValues)
        {
            this.initialValues = initialValues;
        }

        public Game Game => gameHandle.Resource;

        /// <summary>
        /// Gets the buffer, created on the first call and recreated when <paramref name="recreate"/> is true.
        /// </summary>
        public unsafe Buffer? Update(bool recreate, out bool hasChanged)
        {
            hasChanged = !created || recreate;
            if (hasChanged)
            {
                created = true;
                buffer?.Dispose();
                buffer = null;

                var description = new BufferDescription(initialValues.Length * sizeof(uint), Flags, GraphicsResourceUsage.Default);
                var viewDescription = new BufferViewDescription() { Flags = Flags, Format = PixelFormat.None };
                fixed (uint* data = initialValues)
                    buffer = BufferExtensions.New(Game.GraphicsDevice, description, viewDescription, (nint)data);
            }
            return buffer;
        }

        public void Dispose()
        {
            buffer?.Dispose();
            buffer = null;
            gameHandle.Dispose();
        }
    }
}
