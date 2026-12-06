#nullable enable
using Stride.Core;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Shaders;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reactive.Linq;
using System.Reflection;
using VL.Core;
using VL.Model;
using VL.Stride.Shaders.ShaderFX;
using ServiceRegistry = VL.Core.ServiceRegistry;
using Variable = Stride.Core.Shaders.Ast.Variable;

namespace VL.Stride.Rendering
{
    static partial class EffectShaderNodes
    {
        static IVLNodeDescription NewShaderFXNode(this IVLNodeDescriptionFactory factory, NameAndVersion name, string shaderName, ShaderMetadata shaderMetadata, IObservable<object>? changes, IServiceRegistry serviceRegistry, GraphicsDevice graphicsDevice)
        {
            return factory.NewNodeDescription(
                name: name,
                category: shaderMetadata.GetCategory("Stride.Rendering.Experimental.ShaderFX"),
                tags: shaderMetadata.Tags,
                fragmented: true,
                invalidated: changes,
                init: buildContext =>
                {
                    var outputType = shaderMetadata.GetShaderFXOutputType(out var innerType);
                    var (_effect, _messages, _) = 
                        CreateEffectInstance("ShaderFXEffect", shaderName, shaderMetadata, serviceRegistry, graphicsDevice);
                    _messages = _messages.AddRange(ShaderCollisions.GetMessages(serviceRegistry, shaderMetadata, shaderName));

                    var _inputs = CreateShaderFXPinDescriptions(GetParameters(_effect), shaderMetadata);
                    var _outputs = new List<IVLPinDescription>() { buildContext.Pin("Output", outputType) };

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

                            var tempParameters = new ParameterCollection(); // only needed for pin construction - parameter updater will later take care of multiple sinks
                            var inputs = CreateParameterPins(_inputs, game.GraphicsDevice, tempParameters);
                            var nodeState = new ShaderFXNodeState(shaderName, nodeBuildContext.NodeContext, _inputs, inputs);

                            var outputMaker = typeof(EffectShaderNodes).GetMethod(nameof(BuildOutput), BindingFlags.Static | BindingFlags.NonPublic) ?? throw new MissingMethodException(nameof(EffectShaderNodes), nameof(BuildOutput));
                            outputMaker = outputMaker.MakeGenericMethod(outputType, innerType);
                            outputMaker.Invoke(null, new object[] { nodeBuildContext, nodeState, inputs });

                            return nodeBuildContext.Node(
                                inputs: inputs,
                                outputs: new[] { nodeState.OutputPin! },
                                update: default,
                                dispose: () =>
                                {
                                    gameHandle.Dispose();
                                });
                        },
                        openEditorAction: () => OpenEditor(shaderMetadata)
                    );
                });
        }

        /// <summary>
        /// The input pins of a ShaderFX node, in order: one for each parameter of the compiled stand-alone effect, one for each uniform of the
        /// shader (see <see cref="ParsedShader.GetUniformInputs"/>), the world matrix if the shader needs it.
        /// </summary>
        internal static List<ParameterPinDescription> CreateShaderFXPinDescriptions(IEnumerable<ParameterKeyInfo> effectParameters, ShaderMetadata shaderMetadata)
        {
            var descriptions = new List<ParameterPinDescription>();
            var usedNames = new HashSet<string>();
            var needsWorld = false;

            foreach (var parameter in effectParameters)
            {
                if (WellKnownParameters.PerDrawMap.ContainsKey(parameter.Key.Name))
                {
                    // Expose World only - all other world dependent parameters we can compute on our own
                    needsWorld = true;
                    continue;
                }

                var description = CreatePinDescription(in parameter, usedNames, shaderMetadata);
                description.KeyGetsCompositionPath = GetsCompositionPath(parameter.Key, shaderMetadata);
                description.OutsideMaterialGroup = IsOutsideMaterialGroup(parameter.Key, shaderMetadata);
                descriptions.Add(description);
            }

            // local input values
            foreach (var key in shaderMetadata.ParsedShader?.GetUniformInputs() ?? Enumerable.Empty<ParameterKey>())
            {
                if (WellKnownParameters.PerDrawMap.ContainsKey(key.Name))
                {
                    needsWorld = true;
                    continue;
                }

                var description = CreatePinDescription(key, 1, usedNames, shaderMetadata);
                description.KeyGetsCompositionPath = GetsCompositionPath(key, shaderMetadata);
                description.OutsideMaterialGroup = IsOutsideMaterialGroup(key, shaderMetadata);
                descriptions.Add(description);
            }

            if (needsWorld)
                descriptions.Add(new ParameterPinDescription(usedNames, TransformationKeys.World));

            return descriptions;
        }

        /// <summary>
        /// Whether the key is of a variable the shader declares itself, not one of a base shader or of Stride.
        /// </summary>
        static bool TryGetDeclaredVariable(ParameterKey key, ShaderMetadata shaderMetadata, [NotNullWhen(true)] out Variable? variable)
        {
            var parsedShader = shaderMetadata.ParsedShader;
            if (parsedShader != null && key.Name == parsedShader.ShaderClass.Name + "." + key.GetVariableName())
                return parsedShader.VariablesByName.TryGetValue(key.GetVariableName(), out variable);
            variable = null;
            return false;
        }

        /// <summary>
        /// Whether the key is of a variable declared by the shader itself which is not a stage variable. The shader is always a composition of a larger
        /// shader, Stride's mixer then appends the composition path to the key of every such variable.
        /// </summary>
        static bool GetsCompositionPath(ParameterKey key, ShaderMetadata shaderMetadata)
        {
            return TryGetDeclaredVariable(key, shaderMetadata, out var variable)
                && !variable.Qualifiers.Contains(global::Stride.Core.Shaders.Ast.Stride.StrideStorageQualifier.Stage);
        }

        /// <summary>
        /// Whether the key is of a variable declared by the shader itself which the renderer of materials doesn't upload. <c>MaterialRenderFeature</c> only fills
        /// the resource group <c>PerMaterial</c> of the effect, which holds the variables declared in <c>cbuffer PerMaterial</c> (values) and in
        /// <c>rgroup PerMaterial</c> (textures, samplers, buffers). All other variables end up in the constant buffer <c>Globals</c> or in the group <c>PerFrame</c>.
        /// A texture declared inside <c>cbuffer PerMaterial</c> is no member of the group either.
        /// </summary>
        static bool IsOutsideMaterialGroup(ParameterKey key, ShaderMetadata shaderMetadata)
        {
            if (key.Type != ParameterKeyType.Value && key.Type != ParameterKeyType.Object)
                return false;

            if (!TryGetDeclaredVariable(key, shaderMetadata, out var variable))
                return false;

            var isResource = key.Type == ParameterKeyType.Object;
            return !(variable.Tags is { } tags && tags.TryGetValue("ConstantBuffer", out var tag)
                && tag is global::Stride.Core.Shaders.Ast.Hlsl.ConstantBuffer block
                && block.Name.Text == "PerMaterial"
                && (block.Type is global::Stride.Core.Shaders.Ast.Stride.StrideConstantBufferType) == isResource); // rgroup or cbuffer
        }

        /// <summary>The pins of the descriptions, in the same order.</summary>
        internal static List<IVLPin> CreateParameterPins(IEnumerable<ParameterPinDescription> descriptions, GraphicsDevice graphicsDevice, ParameterCollection parameters)
        {
            return descriptions.Select(d => d.CreatePin(graphicsDevice, parameters)).ToList();
        }

        // For example T = SetVar<Vector3> and TInner = Vector3
        static void BuildOutput<T, TInner>(NodeBuilding.NodeInstanceBuildContext context, ShaderFXNodeState nodeState, IReadOnlyList<IVLPin> inputPins)
        {
            nodeState.OutputPin = context.Output(CreateOutputGetter<T, TInner>(nodeState, inputPins));
        }

        internal static Func<T?> CreateOutputGetter<T, TInner>(ShaderFXNodeState nodeState, IReadOnlyList<IVLPin> inputPins)
        {
            var compositionPins = inputPins.OfType<ShaderFXPin>().ToList();
            var inputs = inputPins.OfType<ParameterPin>().ToList();
            var pinsSubscribedByTheGraph = inputs.Where(nodeState.PinsWithCompositionPath.Contains).ToList();
            var pinsSubscribedNow = inputs.Except(pinsSubscribedByTheGraph).ToList();

            Func<T?> getOutput = () =>
            {
                //check shader fx inputs
                var shaderChanged = nodeState.CurrentComputeNode == null;
                for (int i = 0; i < compositionPins.Count; i++)
                {
                    shaderChanged |= compositionPins[i].ShaderSourceChanged;
                    compositionPins[i].ShaderSourceChanged = false; //change seen
                }

                if (shaderChanged)
                {


                    Func<ShaderGeneratorContext, MaterialComputeColorKeys, ShaderClassCode> getShaderSource =
                        (c, k) =>
                        {
                            var source = new ShaderClassSource(nodeState.ShaderName);

                            //let the pins subscribe to the parameter collection of the sink
                            foreach (var pin in pinsSubscribedNow)
                                pin.SubscribeTo(c);

                            c.RegisterNode(source, nodeState.NodeContext, nodeState.PinsWithCompositionPath, nodeState.VariablesOutsideMaterialGroup);

                            return source;
                        };

                    var newComputeNode = CreateComputeNode<T, TInner>(getShaderSource, compositionPins);
                    nodeState.CurrentComputeNode = newComputeNode;

                    if (typeof(TInner) == typeof(VoidOrUnknown))
                        nodeState.CurrentOutputValue = nodeState.CurrentComputeNode;
                    else
                        nodeState.CurrentOutputValue = ShaderFXUtils.DeclAndSetVar(nodeState.ShaderName + "Result", newComputeNode);
                }

                return (T?)nodeState.CurrentOutputValue;
            };

            return getOutput;
        }

        /// <summary>
        /// The compute node of the shader. A shader which derives from a shader interface (see <see cref="ShaderInterfaceAttribute"/>) outputs
        /// a node which implements the C# interface of it, so that it fits the pins of that type.
        /// </summary>
        static ShaderFXNode<TInner> CreateComputeNode<T, TInner>(Func<ShaderGeneratorContext, MaterialComputeColorKeys, ShaderClassCode> getShaderSource, IList<ShaderFXPin> inputs)
        {
            // TODO: generate such classes from the interface and the ShaderInterfaceAttribute
            if (typeof(T) == typeof(ISdf))
                return (ShaderFXNode<TInner>)(object)new SdfShaderFXNode(getShaderSource, inputs);

            return new ShaderFXNode<TInner>(getShaderSource, inputs);
        }

        internal class ShaderFXNodeState
        {
            public readonly string ShaderName;
            public IVLPin? OutputPin;
            public object? CurrentOutputValue;
            public object? CurrentComputeNode;

            /// <summary>The context of the node in the patch, null if the node is not created from a patch (the warnings of the node are then not shown).</summary>
            public readonly NodeContext? NodeContext;

            /// <summary>The pins whose keys get the composition path of the shader, see <see cref="ParameterPinDescription.KeyGetsCompositionPath"/>.</summary>
            public readonly IReadOnlyList<ParameterPin> PinsWithCompositionPath;

            /// <summary>The names of the variables with a pin which the renderer of materials doesn't upload, see <see cref="ParameterPinDescription.OutsideMaterialGroup"/>.</summary>
            public readonly IReadOnlyList<string> VariablesOutsideMaterialGroup;

            /// <param name="descriptions">The pin descriptions of the node.</param>
            /// <param name="pins">The pins created from <paramref name="descriptions"/>, in the same order.</param>
            public ShaderFXNodeState(string shaderName, NodeContext? nodeContext, IReadOnlyList<ParameterPinDescription> descriptions, IReadOnlyList<IVLPin> pins)
            {
                ShaderName = shaderName;
                NodeContext = nodeContext;

                var pinsWithCompositionPath = new List<ParameterPin>();
                var variablesOutsideMaterialGroup = new List<string>();
                for (int i = 0; i < descriptions.Count; i++)
                {
                    if (descriptions[i].KeyGetsCompositionPath && pins[i] is ParameterPin pin)
                        pinsWithCompositionPath.Add(pin);
                    if (descriptions[i].OutsideMaterialGroup)
                        variablesOutsideMaterialGroup.Add(descriptions[i].Key.GetVariableName());
                }
                PinsWithCompositionPath = pinsWithCompositionPath;
                VariablesOutsideMaterialGroup = variablesOutsideMaterialGroup;
            }
        }
    }

    interface IShaderFXNode
    {
        IList<ShaderFXPin> InputPins { get; }
    }

    class ShaderFXNode<T> : GenericComputeNode<T>, IShaderFXNode
    {
        public ShaderFXNode(Func<ShaderGeneratorContext, MaterialComputeColorKeys, ShaderClassCode> getShaderSource, IList<ShaderFXPin> inputs)
            : base(getShaderSource, inputs.Select(p => new KeyValuePair<string, IComputeNode>(p.Key.Name, p.GetValueOrDefault())))
        {
            InputPins = inputs;
        }

        public IList<ShaderFXPin> InputPins { get; }
    }

    /// <summary>The compute node of a shader which derives from the shader interface <c>ISdf</c>.</summary>
    class SdfShaderFXNode : ShaderFXNode<VoidOrUnknown>, ISdf
    {
        public SdfShaderFXNode(Func<ShaderGeneratorContext, MaterialComputeColorKeys, ShaderClassCode> getShaderSource, IList<ShaderFXPin> inputs)
            : base(getShaderSource, inputs)
        {
        }
    }
}
