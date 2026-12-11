#nullable enable
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.ComputeEffect;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using VL.Core;
using VL.Model;
using VL.Stride.Graphics;
using VL.Stride.Rendering.ComputeEffect;
using Buffer = Stride.Graphics.Buffer;
using ComputeShaderBaseKeys = Stride.Rendering.ComputeEffect.ComputeShaderBaseKeys;
using ServiceRegistry = VL.Core.ServiceRegistry;

namespace VL.Stride.Rendering
{
    static partial class EffectShaderNodes
    {
        static IVLNodeDescription NewComputeEffectShaderNode(this IVLNodeDescriptionFactory factory, NameAndVersion name, string shaderName, ShaderMetadata shaderMetadata, IObservable<object>? changes, IServiceRegistry serviceRegistry, GraphicsDevice graphicsDevice)
        {
            return factory.NewNodeDescription(
                name: name,
                category: shaderMetadata.GetCategory("Stride.Rendering.ComputeShaders"),
                tags: shaderMetadata.Tags,
                fragmented: true,
                invalidated: changes,
                init: buildContext =>
                {
                    var _parameters = new ParameterCollection();
                    _parameters.Set(ComputeShaderBaseKeys.ThreadGroupCountGlobal, Int3.One);
                    _parameters.Set(ComputeEffectShaderKeys.ThreadNumbers, Int3.One);

                    var (_effect, _messages, shaderMixinSource) = 
                        CreateEffectInstance("ComputeFXEffect", shaderName, shaderMetadata, serviceRegistry, graphicsDevice, _parameters);
                    _messages = _messages.AddRange(ShaderCollisions.GetMessages(serviceRegistry, shaderMetadata, shaderName));

                    var _dispatcherInput = new PinDescription<IComputeEffectDispatcher>("Dispatcher");
                    var _threadNumbersInput = new PinDescription<Int3>("Thread Group Size", Int3.One);
                    var _inputs = new List<IVLPinDescription>()
                    {
                            _dispatcherInput,
                            _threadNumbersInput
                    };
                    var _outputs = new List<IVLPinDescription>() { buildContext.Pin("Output", typeof(IGraphicsRendererBase)) };

                    var usedNames = new HashSet<string>()
                    {
                            "Enabled"
                    };

                    foreach (var parameter in GetParameters(_effect, shaderMetadata))
                    {
                        _inputs.Add(CreatePinDescription(in parameter, usedNames, shaderMetadata));
                    }

                    IVLPinDescription _enabledInput;

                    _inputs.Add(_enabledInput = new PinDescription<bool>("Enabled", defaultValue: true));

                    return buildContext.Node(
                        inputs: _inputs,
                        outputs: _outputs,
                        messages: _messages,
                        summary: shaderMetadata.Summary,
                        remarks: shaderMetadata.Remarks,
                        filePath: shaderMetadata?.FilePath,
                        newNode: nodeBuildContext =>
                        {
                            var gameHandle = AppHost.Current.Services.GetGameHandle();
                            var game = gameHandle.Resource;

                            // Needed by preprocessor (#include "x.hlsl")
                            if (shaderMetadata != null)
                                game.EffectSystem.GetShaderSourceManager().RegisterFilePath(shaderMetadata);

                            // Ensure we operate on the proper device
                            var graphicsDevice = game.GraphicsDevice;

                            var renderContext = RenderContext.GetShared(gameHandle.Resource.Services);
                            var mixinParams = BuildBaseMixin(shaderName, shaderMetadata, graphicsDevice, out var shaderMixinSource);
                            var effect = new VLComputeEffectShader(renderContext, shaderName, mixinParams);
                            var inputs = new List<IVLPin>();
                            var parameterPins = new List<(ParameterPinDescription Description, IVLPin Pin)>();
                            var enabledInput = default(IVLPin);
                            foreach (var _input in _inputs)
                            {
                                    // Handle the predefined pins first
                                    if (_input == _dispatcherInput)
                                    inputs.Add(nodeBuildContext.Input<IComputeEffectDispatcher>(setter: v => effect.Dispatcher = v));
                                else if (_input == _threadNumbersInput)
                                    inputs.Add(nodeBuildContext.Input<Int3>(setter: v => effect.ThreadGroupSize = v));
                                else if (_input == _enabledInput)
                                    inputs.Add(enabledInput = nodeBuildContext.Input<bool>(v => effect.Enabled = v, effect.Enabled));
                                else if (_input is ParameterPinDescription parameterPinDescription)
                                {
                                    var pin = parameterPinDescription.CreatePin(graphicsDevice, effect.Parameters);
                                    parameterPins.Add((parameterPinDescription, pin));
                                    inputs.Add(pin);
                                }
                            }

                            var compositionPins = inputs.OfType<ShaderFXPin>().ToList();
                            var countPins = GetCountPins(parameterPins);

                            var effectOutput = nodeBuildContext.Output(() =>
                            {
                                UpdateCompositions(compositionPins, graphicsDevice, effect.Parameters, shaderMixinSource, effect.Subscriptions);
                                BindCounts(countPins, effect.Parameters);

                                return effect;
                            });

                            return nodeBuildContext.Node(
                                inputs: inputs,
                                outputs: new[] { effectOutput },
                                update: default,
                                dispose: () =>
                                {
                                    effect.Dispose();
                                    gameHandle.Dispose();
                                });
                        },
                        openEditorAction: () => OpenEditor(shaderMetadata)
                    );
                });
        }

        /// <summary>
        /// The pins of buffer members <c>&lt;Name&gt;Count</c> next to a buffer member <c>&lt;Name&gt;</c>, such as <c>ParticlesCount</c> next to
        /// <c>Particles</c>: while not connected, the node binds them to the count of the buffer on <c>&lt;Name&gt;</c> (<see cref="BufferCounter"/>).
        /// </summary>
        internal static List<(IVLPin<Buffer> Buffer, IVLPin<Buffer> Count, ObjectParameterKey<Buffer> CountKey)> GetCountPins(List<(ParameterPinDescription Description, IVLPin Pin)> parameterPins)
        {
            var bufferPins = new Dictionary<string, (IVLPin<Buffer> Pin, ObjectParameterKey<Buffer> Key)>();
            foreach (var (description, pin) in parameterPins)
            {
                if (description.Key is ObjectParameterKey<Buffer> key && pin is IVLPin<Buffer> bufferPin)
                    bufferPins[key.Name] = (bufferPin, key);
            }

            var countPins = new List<(IVLPin<Buffer>, IVLPin<Buffer>, ObjectParameterKey<Buffer>)>();
            foreach (var (name, (countPin, countKey)) in bufferPins)
            {
                if (name.EndsWith("Count", StringComparison.Ordinal) && bufferPins.TryGetValue(name[..^"Count".Length], out var buffer))
                    countPins.Add((buffer.Pin, countPin, countKey));
            }
            return countPins;
        }

        /// <summary>
        /// Binds each count pin of <see cref="GetCountPins"/>: a connected one wins, an unconnected one gets the count of its buffer.
        /// </summary>
        internal static void BindCounts(List<(IVLPin<Buffer> Buffer, IVLPin<Buffer> Count, ObjectParameterKey<Buffer> CountKey)> countPins, ParameterCollection parameters)
        {
            foreach (var (bufferPin, countPin, countKey) in countPins)
                parameters.Set(countKey, (countPin.Value ?? bufferPin.Value?.GetCounter())!);
        }
    }
}
