using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using System.Runtime.CompilerServices;
using VL.Lib.Basics.Video;
using CommandList = Stride.Graphics.CommandList;
using PipelineState = Stride.Graphics.PipelineState;

namespace VL.Stride.Graphics;

/// <summary>
/// The Direct3D 11 implementation of <see cref="NativeInterop.RestoreCommandListState"/>. All access to Stride's internals
/// for it lives here so it can be adapted in one place when Stride changes.
/// </summary>
static unsafe class D3D11StateRestore
{
    // Keep in sync with Stride.Graphics.PipelineState.Apply (Direct3D11)
    public static void Restore(CommandList commandList)
    {
        var pipelineState = commandList.currentPipelineState();
        var context = commandList.nativeDeviceContext();
        if (pipelineState is null || context is null)
            return;

        context->CSSetShader(pipelineState.computeShader(), ppClassInstances: null, NumClassInstances: 0);
        context->VSSetShader(pipelineState.vertexShader(), ppClassInstances: null, NumClassInstances: 0);
        context->PSSetShader(pipelineState.pixelShader(), ppClassInstances: null, NumClassInstances: 0);
        context->HSSetShader(pipelineState.hullShader(), ppClassInstances: null, NumClassInstances: 0);
        context->DSSetShader(pipelineState.domainShader(), ppClassInstances: null, NumClassInstances: 0);
        context->GSSetShader(pipelineState.geometryShader(), ppClassInstances: null, NumClassInstances: 0);

        // Blend factor and stencil reference are not part of the pipeline state, keep the current ones
        var blendFactor = stackalloc float[4];
        context->OMGetBlendState(ppBlendState: null, blendFactor, pSampleMask: null);
        context->OMSetBlendState(pipelineState.blendState(), blendFactor, pipelineState.sampleMask());
        context->RSSetState(pipelineState.rasterizerState());
        uint stencilRef;
        context->OMGetDepthStencilState(ppDepthStencilState: null, &stencilRef);
        context->OMSetDepthStencilState(pipelineState.depthStencilState(), stencilRef);

        context->IASetInputLayout(pipelineState.inputLayout());
        context->IASetPrimitiveTopology(pipelineState.primitiveTopology());
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currentPipelineState")]
    static extern ref PipelineState currentPipelineState(this CommandList self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "nativeDeviceContext")]
    static extern ref ID3D11DeviceContext* nativeDeviceContext(this CommandList self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "vertexShader")]
    static extern ref ID3D11VertexShader* vertexShader(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "geometryShader")]
    static extern ref ID3D11GeometryShader* geometryShader(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "pixelShader")]
    static extern ref ID3D11PixelShader* pixelShader(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hullShader")]
    static extern ref ID3D11HullShader* hullShader(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "domainShader")]
    static extern ref ID3D11DomainShader* domainShader(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "computeShader")]
    static extern ref ID3D11ComputeShader* computeShader(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "blendState")]
    static extern ref ID3D11BlendState* blendState(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "sampleMask")]
    static extern ref uint sampleMask(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "rasterizerState")]
    static extern ref ID3D11RasterizerState* rasterizerState(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "depthStencilState")]
    static extern ref ID3D11DepthStencilState* depthStencilState(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "inputLayout")]
    static extern ref ID3D11InputLayout* inputLayout(this PipelineState self);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "primitiveTopology")]
    static extern ref D3DPrimitiveTopology primitiveTopology(this PipelineState self);
}
