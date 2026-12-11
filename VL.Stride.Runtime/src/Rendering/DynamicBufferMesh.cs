#nullable enable
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using System.ComponentModel;
using VL.Stride.Rendering;
using Buffer = Stride.Graphics.Buffer;

[assembly: ImportType(typeof(DynamicBufferMesh))]

namespace VL.Stride.Rendering
{
    /// <summary>
    /// Creates a mesh drawing the vertices of a vertex buffer, optionally through an index buffer and with the arguments of an args buffer.
    /// </summary>
    [ProcessNode(Category = "Stride.Models.Meshes", FragmentSelection = FragmentSelection.Explicit)]
    public sealed class DynamicBufferMesh
    {
        private static readonly BoundingBox unitBoundingBox = new(new Vector3(-0.5f), new Vector3(0.5f));

        private Buffer? vertexBuffer;
        private VertexDeclaration? vertexDeclaration;
        private PrimitiveType topology;
        private Buffer? indices;
        private bool is32Bit;
        private Buffer? drawArgsBuffer;
        private bool initialized;
        private Mesh? mesh;

        [Fragment]
        public DynamicBufferMesh()
        {
        }

        /// <param name="vertexBuffer">The vertex buffer, a buffer with the VertexBuffer flag.</param>
        /// <param name="vertexDeclaration">The layout of a vertex in the vertex buffer.</param>
        /// <param name="topology">How the vertices form primitives.</param>
        /// <param name="indices">An optional index buffer. If connected, the mesh draws the vertices it lists.</param>
        /// <param name="is32Bit">Whether the indices are 32 bit integers, otherwise 16 bit.</param>
        /// <param name="drawArgsBuffer">An optional args buffer. If connected, the mesh is drawn indirectly with its arguments.</param>
        [Fragment]
        public void Update(
            Buffer? vertexBuffer,
            VertexDeclaration? vertexDeclaration,
            [DefaultValue(PrimitiveType.TriangleList)] PrimitiveType topology,
            Buffer? indices,
            [Pin(Name = "Is 32Bit"), DefaultValue(true)] bool is32Bit,
            [Pin(Name = "DrawArgsBuffer")] Buffer? drawArgsBuffer)
        {
            var changed = !initialized
                || vertexBuffer != this.vertexBuffer
                || vertexDeclaration != this.vertexDeclaration
                || topology != this.topology
                || indices != this.indices
                || is32Bit != this.is32Bit
                || drawArgsBuffer != this.drawArgsBuffer;

            initialized = true;
            this.vertexBuffer = vertexBuffer;
            this.vertexDeclaration = vertexDeclaration;
            this.topology = topology;
            this.indices = indices;
            this.is32Bit = is32Bit;
            this.drawArgsBuffer = drawArgsBuffer;

            if (changed && vertexBuffer != null && vertexDeclaration != null && (vertexBuffer.ViewFlags & BufferFlags.VertexBuffer) != 0)
                mesh = CreateMesh(vertexBuffer, vertexDeclaration, topology, indices, is32Bit, drawArgsBuffer);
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

        private static Mesh CreateMesh(Buffer vertexBuffer, VertexDeclaration vertexDeclaration, PrimitiveType topology, Buffer? indices, bool is32Bit, Buffer? drawArgsBuffer)
        {
            var vertexCount = vertexBuffer.SizeInBytes / vertexDeclaration.VertexStride;
            var draw = new MeshDrawIndirect()
            {
                VertexBuffers = [new VertexBufferBinding(vertexBuffer, vertexDeclaration, vertexCount)],
                PrimitiveType = topology,
                DrawCount = vertexCount,
            };

            if (indices != null)
            {
                var indexCount = indices.SizeInBytes / (is32Bit ? 4 : 2);
                draw.IndexBuffer = new IndexBufferBinding(indices, is32Bit, indexCount);
                draw.DrawCount = indexCount;
            }

            if (drawArgsBuffer != null)
                draw.DrawArgs = drawArgsBuffer;

            return new Mesh() { Draw = draw, BoundingBox = unitBoundingBox };
        }
    }
}
