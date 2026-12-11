#nullable enable
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using System;
using System.ComponentModel;
using VL.Core;
using VL.Model;
using VL.Stride.Graphics;
using VL.Stride.Rendering;
using Buffer = Stride.Graphics.Buffer;

[assembly: ImportType(typeof(DynamicBufferMesh))]

namespace VL.Stride.Rendering
{
    /// <summary>
    /// Creates a mesh drawing the vertices of a vertex buffer, optionally through an index buffer, and indirectly with the
    /// count of a counted buffer or with the arguments of an args buffer.
    /// </summary>
    [ProcessNode(Category = "Stride.Models.Meshes", FragmentSelection = FragmentSelection.Explicit)]
    public sealed class DynamicBufferMesh : IDisposable
    {
        private static readonly BoundingBox unitBoundingBox = new(new Vector3(-0.5f), new Vector3(0.5f));

        private readonly MissingCounterWarning missingCounterWarning;
        private Inputs? inputs;
        private Mesh? mesh;

        [Fragment]
        public DynamicBufferMesh([Pin(Visibility = PinVisibility.Hidden)] NodeContext nodeContext)
        {
            missingCounterWarning = new(nodeContext, "Counted Buffer");
        }

        /// <param name="vertexBuffer">The vertex buffer, a buffer with the VertexBuffer flag.</param>
        /// <param name="vertexDeclaration">The layout of a vertex in the vertex buffer.</param>
        /// <param name="topology">How the vertices form primitives.</param>
        /// <param name="indices">An optional index buffer. If connected, the mesh draws the vertices it lists.</param>
        /// <param name="is32Bit">Whether the indices are 32 bit integers, otherwise 16 bit.</param>
        /// <param name="drawArgsBuffer">An optional args buffer. If connected, the mesh is drawn indirectly with its arguments.</param>
        /// <param name="countedBuffer">An optional append or counter buffer. If connected, the mesh is drawn indirectly with its count in the count slot, and the draw args buffer is not used.</param>
        /// <param name="countSlot">Whether the count of the counted buffer is the number of vertices (indices of an indexed mesh) or of instances.</param>
        [Fragment]
        public void Update(
            Buffer? vertexBuffer,
            VertexDeclaration? vertexDeclaration,
            [DefaultValue(PrimitiveType.TriangleList)] PrimitiveType topology,
            Buffer? indices,
            [Pin(Name = "Is 32Bit"), DefaultValue(true)] bool is32Bit,
            [Pin(Name = "DrawArgsBuffer")] Buffer? drawArgsBuffer,
            [Pin(Visibility = PinVisibility.Optional)] Buffer? countedBuffer,
            [Pin(Visibility = PinVisibility.Optional), DefaultValue(CountSlot.Vertices)] CountSlot countSlot)
        {
            missingCounterWarning.Update(countedBuffer);

            var newInputs = new Inputs(vertexBuffer, vertexDeclaration, topology, indices, is32Bit, drawArgsBuffer, countedBuffer, countSlot);
            if (newInputs == inputs)
                return;

            inputs = newInputs;
            if (vertexBuffer != null && vertexDeclaration != null && (vertexBuffer.ViewFlags & BufferFlags.VertexBuffer) != 0)
            {
                DisposeDraw();
                mesh = CreateMesh(newInputs, vertexBuffer, vertexDeclaration);
            }
        }

        /// <returns>The mesh, or null until a vertex buffer and its vertex declaration are connected.</returns>
        [Fragment]
        [return: Pin(Name = "Output")]
        public Mesh? GetMesh() => mesh;

        /// <param name="boundingBox">Sets the bounding box, If not connected, it is set to the unit cube centered at the origin in obect sapce.</param>
        [Fragment]
        public void SetBoundingBox(BoundingBox boundingBox)
        {
            mesh?.BoundingBox = boundingBox;
        }

        public void Dispose()
        {
            DisposeDraw();
            missingCounterWarning.Dispose();
        }

        // The draw of a replaced mesh releases the args it owns for its counted buffer
        private void DisposeDraw() => (mesh?.Draw as MeshDrawIndirect)?.Dispose();

        private static Mesh CreateMesh(Inputs inputs, Buffer vertexBuffer, VertexDeclaration vertexDeclaration)
        {
            var vertexCount = vertexBuffer.SizeInBytes / vertexDeclaration.VertexStride;
            var draw = new MeshDrawIndirect()
            {
                VertexBuffers = [new VertexBufferBinding(vertexBuffer, vertexDeclaration, vertexCount)],
                PrimitiveType = inputs.Topology,
                DrawCount = vertexCount,
                DrawArgs = inputs.DrawArgsBuffer,
                CountedBuffer = inputs.CountedBuffer,
                CountSlot = inputs.CountSlot,
            };

            if (inputs.Indices != null)
            {
                var indexCount = inputs.Indices.SizeInBytes / (inputs.Is32Bit ? 4 : 2);
                draw.IndexBuffer = new IndexBufferBinding(inputs.Indices, inputs.Is32Bit, indexCount);
                draw.DrawCount = indexCount;
            }

            return new Mesh() { Draw = draw, BoundingBox = unitBoundingBox };
        }

        private readonly record struct Inputs(
            Buffer? VertexBuffer, VertexDeclaration? VertexDeclaration, PrimitiveType Topology, Buffer? Indices, bool Is32Bit,
            Buffer? DrawArgsBuffer, Buffer? CountedBuffer, CountSlot CountSlot);
    }
}
