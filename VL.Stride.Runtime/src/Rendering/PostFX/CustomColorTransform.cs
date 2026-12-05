#nullable enable
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Images;
using Stride.Rendering.Materials;
using Stride.Shaders;
using System;
using System.Collections.Generic;
using System.Reactive.Disposables;
using VL.Core;
using VL.Lib.Basics.Resources;
using VL.Stride.Rendering.PostFX.Internal;
using VL.Stride.Shaders.ShaderFX;
using VL.Stride.Shaders.ShaderFX.Control;

namespace VL.Stride.Rendering.PostFX;

/// <summary>
/// Allows to patch a custom <see cref="ColorTransform"/> with ShaderFX.
/// </summary>
[ProcessNode(Name = "CustomColorTransform")]
public sealed class CustomColorTransformNode : IDisposable
{
    private static readonly SetVar<Color4> _defaultOutput = ShaderFXUtils.Constant(Color4.Black);
    private static readonly SetVar<Color4> _sourceColor = ShaderFXUtils.Semantic<Color4>("SOURCECOLOR", "SourceColor");

    private readonly IResourceHandle<GraphicsDevice> _deviceHandle;

    private CreateHandler? _createHandler;
    private ColorTransformUpdateHandler? _updateHandler;
    private object? _state;
    private SetVar<Color4>? _lastOutput;
    private CustomColorTransform? _colorTransform;

    public CustomColorTransformNode()
    {
        _deviceHandle = AppHost.Current.Services.GetDeviceHandle();
    }

    [return: Pin(Name = "Output")]
    public ColorTransform? Update(CreateHandler create, ColorTransformUpdateHandler update)
    {
        _createHandler = create;
        _updateHandler = update;

        if (_createHandler is null || _updateHandler is null)
            return null;

        if (_state is null)
            _createHandler(out _state);

        _updateHandler(_state, _sourceColor, out _state, out var output);

        if (output is null)
            output = _defaultOutput;

        if (output != _lastOutput)
        {
            _lastOutput = output;

            _colorTransform?.Dispose();
            _colorTransform = new CustomColorTransform(_deviceHandle.Resource, output);
        }

        return _colorTransform;
    }

    public void Dispose()
    {
        _colorTransform?.Dispose();
        _colorTransform = null;
        _deviceHandle.Dispose();
    }

    private sealed class CustomColorTransform : ColorTransform, IDisposable
    {
        /// <summary>The effect of the transform, see CustomColorTransform.sdfx. The group mixes it in by the name of its shader.</summary>
        private const string EffectName = "CustomColorTransform";

        private readonly CompositeDisposable _subscriptions = new();
        private TransformCopier _copier;

        public CustomColorTransform(GraphicsDevice device, SetVar<Color4> output)
            : base(EffectName)
        {
            var value = output.GetVarValue();
            var graph = ShaderGraph.BuildFinalShaderGraph(value);
            var @do = new Do<Color4>(graph, value);
            var context = ShaderGraph.NewShaderGeneratorContext(device, Parameters, _subscriptions);
            var key = new MaterialComputeColorKeys(MaterialKeys.DiffuseMap, MaterialKeys.DiffuseValue, Color.White);
            InputGraph = @do.GenerateShaderSource(context, key);

            // The pins of non-stage variables write the path of their shader instance in the effect (like ".Value.Computes[0].Before.InputGraph")
            if (context.GetRegisteredNodes().Count > 0)
                context.ResolveCompositionPaths(ShaderGraph.GenerateEffectMixin(EffectName, Parameters));
        }

        public ShaderSource InputGraph
        {
            get => Parameters.Get(CustomColorTransformKeys.InputGraph);
            private set => Parameters.Set(CustomColorTransformKeys.InputGraph, value);
        }

        // Stride's own copier (ColorTransformBase) is not used: it would lay out the parameters of the transform for the keys of the group which
        // end with the key root and only finds keys registered globally by name, ours are not.
        public override void PrepareParameters(ColorTransformContext context, ParameterCollection parentCollection, string keyRoot)
        {
            _copier = new TransformCopier(parentCollection, Parameters, keyRoot);
        }

        public override void UpdateParameters(ColorTransformContext context)
        {
            _copier.Copy();
        }

        public void Dispose() => _subscriptions.Dispose();
    }

    /// <summary>
    /// Carries the values of the parameters of a transform to the parameters of its group: a value is written to the key of the group with the same name
    /// plus the key root of the transform (variables of shader instances, their keys got the path of the instance in the group's effect), if the group has
    /// none to the key with the same name (<c>stage</c> variables, they are the same for all transforms). Values without such a key are skipped, keys the
    /// transform has no value for stay as they are.
    /// </summary>
    private sealed class TransformCopier
    {
        private readonly ParameterCollection _destination;
        private readonly ParameterCollection _source;
        private readonly string _keyRoot;
        private readonly Dictionary<string, ParameterKeyInfo> _destinationKeys = new();
        private Step[] _copies = [];
        private int _sourceKeyCount = -1;

        /// <summary>The place of a value in the source and the place it goes to, <see cref="Size"/> is 0 for objects.</summary>
        private readonly record struct Step(int SourceOffsetOrSlot, int DestinationOffsetOrSlot, int Size);

        public TransformCopier(ParameterCollection destination, ParameterCollection source, string keyRoot)
        {
            _destination = destination;
            _source = source;
            _keyRoot = keyRoot;
            foreach (var info in destination.Layout.LayoutParameterKeyInfos)
                _destinationKeys[info.Key.Name] = info;
        }

        public void Copy()
        {
            // The source has no layout, keys are added as pins subscribe
            if (_source.ParameterKeyInfos.Count != _sourceKeyCount)
                ResolveCopies();

            var sourceData = _source.DataValues;
            var destinationData = _destination.DataValues;
            foreach (var copy in _copies)
            {
                if (copy.Size > 0)
                    System.Buffer.BlockCopy(sourceData, copy.SourceOffsetOrSlot, destinationData, copy.DestinationOffsetOrSlot, copy.Size);
                else
                    _destination.ObjectValues[copy.DestinationOffsetOrSlot] = _source.ObjectValues[copy.SourceOffsetOrSlot];
            }
        }

        private void ResolveCopies()
        {
            var sourceKeys = _source.ParameterKeyInfos;
            var copies = new List<Step>();
            for (int i = 0; i < sourceKeys.Count; i++)
            {
                var sourceInfo = sourceKeys[i];
                var type = sourceInfo.Key.Type;
                if (type != ParameterKeyType.Value && type != ParameterKeyType.Object)
                    continue;

                if (!_destinationKeys.TryGetValue(sourceInfo.Key.Name + _keyRoot, out var destinationInfo)
                    && !_destinationKeys.TryGetValue(sourceInfo.Key.Name, out destinationInfo))
                    continue;

                if (type == ParameterKeyType.Value)
                {
                    // Never more than the target holds
                    var size = Math.Min(GetSize(sourceInfo), GetSize(destinationInfo));
                    copies.Add(new Step(sourceInfo.Offset, destinationInfo.Offset, size));
                }
                else
                {
                    copies.Add(new Step(sourceInfo.BindingSlot, destinationInfo.BindingSlot, 0));
                }
            }
            _copies = copies.ToArray();
            _sourceKeyCount = sourceKeys.Count;
        }

        private static int GetSize(ParameterKeyInfo info)
        {
            var size = info.Key.Size;
            if (info.Count > 1)
                size += (info.Count - 1) * ((size + 15) & ~15); // elements of arrays are aligned to float4
            return size;
        }
    }
}
