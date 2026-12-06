using NUnit.Framework;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.ComputeEffect;
using Stride.Rendering.Materials;
using Stride.Shaders;
using VL.Core;
using VL.Stride.Rendering;
using VL.Stride.Shaders.ShaderFX;
using VL.Stride.Shaders.ShaderFX.Control;
using Buffer = Stride.Graphics.Buffer;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// One instance of a ShaderFX shader as the node of the node factory builds it: the pins for the uniforms of the shader and the output
/// (<c>SetVar</c> of the compute node), both created by the production code of <c>EffectShaderNodes</c>.
/// </summary>
interface IShaderFXInstance
{
    string ShaderName { get; }
    void Set(string variable, object value);

    /// <summary>The source the node generated last (<see cref="GenericComputeNode{TOut}.ShaderClass"/>), null before the first generation.</summary>
    ShaderClassCode? ShaderClass { get; }

    /// <summary>The parameter collections the node generated with, one entry per generation (<see cref="GenericComputeNode{TOut}.ParameterCollections"/>).</summary>
    IReadOnlyList<ParameterCollection> ParameterCollections { get; }
}

/// <summary>
/// The pins of a ShaderFX node as the node factory creates them (<see cref="EffectShaderNodes.CreateShaderFXPinDescriptions"/>): for the parameters
/// of the compiled stand-alone effect and for the uniforms of the shader.
/// </summary>
sealed class ShaderFXPins
{
    readonly Dictionary<string, IVLPin> pins = new();

    public ShaderFXPins(string shaderName)
    {
        var metadata = StrideHarness.GetShaderMetadata(shaderName);
        Descriptions = ShaderFXPinDescriptions.Create(shaderName, metadata);

        // Like the node does: pins are created with a parameter collection of their own, the graph subscribes its collections later
        All = EffectShaderNodes.CreateParameterPins(Descriptions, StrideHarness.GraphicsDevice, new ParameterCollection());
        for (int i = 0; i < Descriptions.Count; i++)
            pins[Descriptions[i].Key.GetVariableName()] = All[i];
    }

    public List<ParameterPinDescription> Descriptions { get; }

    public List<IVLPin> All { get; }

    public IVLPin this[string name] => pins[name];
}

sealed class ShaderFXInstance<T> : IShaderFXInstance where T : struct
{
    readonly ShaderFXPins pins;
    readonly Func<SetVar<T>?> getOutput;

    public ShaderFXInstance(string shaderName, NodeContext? node = null)
    {
        ShaderName = shaderName;
        pins = new ShaderFXPins(shaderName);
        state = new EffectShaderNodes.ShaderFXNodeState(shaderName, node, pins.Descriptions, pins.All);
        getOutput = EffectShaderNodes.CreateOutputGetter<SetVar<T>, T>(state, pins.All);
    }

    readonly EffectShaderNodes.ShaderFXNodeState state;

    public ShaderClassCode? ShaderClass => (state.CurrentComputeNode as GenericComputeNode<T>)?.ShaderClass;

    public IReadOnlyList<ParameterCollection> ParameterCollections => (state.CurrentComputeNode as GenericComputeNode<T>)?.ParameterCollections ?? [];

    public string ShaderName { get; }

    public SetVar<T> Output => getOutput()!;

    public void Set(string variable, object value) => pins[variable].Value = value;
}

/// <summary>
/// A ShaderFX node whose shader derives from none of the compute shaders: its output is the compute node itself, like for the extensions of
/// materials. Has pins for the compositions too.
/// </summary>
sealed class ShaderFXExtensionInstance : IShaderFXInstance
{
    readonly ShaderFXPins pins;
    readonly Func<IComputeNode?> getOutput;

    public ShaderFXExtensionInstance(string shaderName, NodeContext? node = null)
    {
        ShaderName = shaderName;
        pins = new ShaderFXPins(shaderName);
        state = new EffectShaderNodes.ShaderFXNodeState(shaderName, node, pins.Descriptions, pins.All);
        getOutput = EffectShaderNodes.CreateOutputGetter<IComputeNode, VoidOrUnknown>(state, pins.All);
    }

    readonly EffectShaderNodes.ShaderFXNodeState state;

    public ShaderClassCode? ShaderClass => (state.CurrentComputeNode as GenericComputeNode<VoidOrUnknown>)?.ShaderClass;

    public IReadOnlyList<ParameterCollection> ParameterCollections => (state.CurrentComputeNode as GenericComputeNode<VoidOrUnknown>)?.ParameterCollections ?? [];

    public string ShaderName { get; }

    public IComputeNode Output => getOutput()!;

    public void Set(string variable, object value) => pins[variable].Value = value;
}

/// <summary>
/// The graph roots of vvvv which compile a ShaderFX graph to an effect.
/// </summary>
public enum GraphRoot
{
    /// <summary><see cref="ShaderGraph.ComposeShader"/></summary>
    TextureFX,
    /// <summary><see cref="ShaderGraph.ComposeDrawShader"/></summary>
    Draw,
    /// <summary><see cref="ShaderGraph.ComposeComputeShader"/></summary>
    Compute,
}

static class ShaderFXGraphs
{
    public const string PlainShader = "ShaderFXFloat4WithInt_Plain_ShaderFX";
    public const string ColorShader = "ShaderFXColorWithInt_Plain_ShaderFX";
    public const string StageShader = "ShaderFXFloat4_Stage_ShaderFX";

    /// <summary>
    /// The shader the test of the root uses: the draw root takes colors for its pixel shader, the others take float4.
    /// </summary>
    public static string GetPlainShader(GraphRoot root) => root == GraphRoot.Draw ? ColorShader : PlainShader;

    /// <summary>
    /// Builds a graph with the given root which contains two instances of the shader, composes it with the production code of
    /// <see cref="ShaderGraph"/> and returns the effect instance whose parameters the compiled effect reads.
    /// </summary>
    public static EffectInstance Compose(GraphRoot root, string shaderName, out IShaderFXInstance a, out IShaderFXInstance b,
        Action<IShaderFXInstance, IShaderFXInstance>? configure = null)
    {
        var device = StrideHarness.GraphicsDevice;
        var services = StrideHarness.Services;

        if (root == GraphRoot.Draw)
        {
            var colorA = new ShaderFXInstance<Color4>(shaderName);
            var colorB = new ShaderFXInstance<Color4>(shaderName);
            a = colorA;
            b = colorB;
            configure?.Invoke(a, b);
            var plus = new BinaryOperation<Color4>("Plus", colorA.Output.GetVarValue(), colorB.Output.GetVarValue());
            var pixelRoot = new Do<Color4>(ShaderGraph.BuildFinalShaderGraph(plus), plus);
            var effect = StrideHarness.Own(ShaderGraph.ComposeDrawShader(device, new ComputeValue<Vector4>(), pixelRoot));
            effect.Initialize(services);
            return effect;
        }
        else
        {
            var vectorA = new ShaderFXInstance<Vector4>(shaderName);
            var vectorB = new ShaderFXInstance<Vector4>(shaderName);
            a = vectorA;
            b = vectorB;
            configure?.Invoke(a, b);
            var plus = new BinaryOperation<Vector4>("Plus", vectorA.Output.GetVarValue(), vectorB.Output.GetVarValue());

            if (root == GraphRoot.TextureFX)
            {
                var valueRoot = new Do<Vector4>(ShaderGraph.BuildFinalShaderGraph(plus), plus);
                var effect = StrideHarness.Own(ShaderGraph.ComposeShader(device, valueRoot));
                effect.Initialize(RenderContext.GetShared(services));
                return effect.EffectInstance;
            }
            else
            {
                var buffer = StrideHarness.Own(Buffer.Structured.New<Vector4>(device, 1, isUnorderedAccess: true));
                var setItem = new SetItemRWBuffer<Vector4>(new DeclBuffer { Resource = buffer }, plus, new ComputeValue<uint>());
                var effect = StrideHarness.Own(ShaderGraph.ComposeComputeShader(device, services, ShaderGraph.BuildFinalShaderGraph(setItem)));
                return effect.EffectInstance;
            }
        }
    }

    public const string EffectNodeShader = "ShaderFXHostLeftRight_TextureFX";

    /// <summary>
    /// Plugs two instances of the shader into the composition pins of an effect node (TextureFX), the way the node does it: pins created by the
    /// production code, the compositions generated by <see cref="EffectShaderNodes.UpdateCompositions"/>.
    /// </summary>
    public static EffectInstance ComposeEffectNode(string shaderName, out IShaderFXInstance a, out IShaderFXInstance b)
        => ComposeEffectNodeEffect(shaderName, out a, out b).EffectInstance;

    /// <summary>The same, returns the effect the node draws with.</summary>
    public static TextureFXEffect ComposeEffectNodeEffect(string shaderName, out IShaderFXInstance a, out IShaderFXInstance b, NodeContext? nodeContext = null)
    {
        var instanceA = new ShaderFXInstance<Vector4>(shaderName, nodeContext);
        var instanceB = new ShaderFXInstance<Vector4>(shaderName, nodeContext);
        a = instanceA;
        b = instanceB;
        return ComposeEffectNodeEffect(EffectNodeShader, new() { ["Left"] = instanceA.Output, ["Right"] = instanceB.Output });
    }

    /// <summary>
    /// The effect of a TextureFX node whose composition pins hold the given compute nodes (by pin name), made the way the node does it: pins created by the
    /// production code, the compositions generated by <see cref="EffectShaderNodes.UpdateCompositions"/>.
    /// </summary>
    public static TextureFXEffect ComposeEffectNodeEffect(string hostShader, Dictionary<string, IComputeNode> compositions)
    {
        var device = StrideHarness.GraphicsDevice;
        var services = StrideHarness.Services;
        var metadata = StrideHarness.GetShaderMetadata(hostShader);

        // The node's pin descriptions come from the parameters of the compiled effect
        var (probe, messages, _) = EffectShaderNodes.CreateEffectInstance("TextureFXEffect", hostShader, metadata, services, device);
        Assert.That(messages, Is.Empty);
        var usedNames = new HashSet<string>();
        var descriptions = EffectShaderNodes.GetParameters(probe)
            .Select(p => EffectShaderNodes.CreatePinDescription(in p, usedNames, metadata))
            .ToList();
        probe.Dispose();

        var effect = StrideHarness.Own(new TextureFXEffect("TextureFXEffect") { Name = hostShader });
        EffectShaderNodes.BuildBaseMixin(hostShader, metadata, device, out var mixin, effect.Parameters);
        var pins = EffectShaderNodes.CreateParameterPins(descriptions, device, effect.Parameters);
        var compositionPins = pins.OfType<ShaderFXPin>().ToList();

        foreach (var (name, node) in compositions)
            compositionPins.Single(p => p.Key.Name == name).AsPin().Value = node;

        EffectShaderNodes.UpdateCompositions(compositionPins, device, effect.Parameters, mixin, effect.Subscriptions);

        effect.Initialize(RenderContext.GetShared(services));
        return effect;
    }

    static IVLPin AsPin(this ShaderFXPin pin) => (IVLPin)pin;

    /// <summary>
    /// One instance whose <c>SetVar</c> is used twice in the graph, so its compute node is generated twice.
    /// </summary>
    public static EffectInstance ComposeInstanceUsedTwice(string shaderName, out IShaderFXInstance instance)
    {
        var device = StrideHarness.GraphicsDevice;
        var typed = new ShaderFXInstance<Vector4>(shaderName);
        instance = typed;
        var setVar = typed.Output;
        var value = setVar.GetVarValue();
        var effect = StrideHarness.Own(ShaderGraph.ComposeShader(device, new Do<Vector4>(new ComputeOrder(setVar, setVar), value)));
        effect.Initialize(RenderContext.GetShared(StrideHarness.Services));
        return effect.EffectInstance;
    }
}

static class ShaderFXPinDescriptions
{
    /// <summary>The input pin descriptions of the ShaderFX node of the shader, built from the compiled stand-alone effect like the node factory does.</summary>
    public static List<ParameterPinDescription> Create(string shaderName, ShaderMetadata metadata)
    {
        var (probe, messages, _) = EffectShaderNodes.CreateEffectInstance("ShaderFXEffect", shaderName, metadata, StrideHarness.Services, StrideHarness.GraphicsDevice);
        Assert.That(messages, Is.Empty);
        var descriptions = EffectShaderNodes.CreateShaderFXPinDescriptions(EffectShaderNodes.GetParameters(probe), metadata);
        probe.Dispose();
        return descriptions;
    }
}
