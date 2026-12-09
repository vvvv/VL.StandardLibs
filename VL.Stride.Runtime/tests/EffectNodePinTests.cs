using NUnit.Framework;
using Stride.Core.Mathematics;
using Stride.Rendering;
using Stride.Rendering.ComputeEffect;
using VL.Core;
using VL.Stride.Rendering;
using VL.Stride.Rendering.ComputeEffect;
using ComputeShaderBaseKeys = Stride.Rendering.ComputeEffect.ComputeShaderBaseKeys;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The input pins of the effect nodes (ComputeFX, DrawFX, TextureFX), as the node factory creates them.
/// </summary>
[TestFixture]
public class EffectNodePinTests : StrideTestFixture
{
    const string Shader = "EffectNodeUnused_ComputeFX";

    /// <summary>
    /// Stride leaves the variables no entry point uses out of the compiled effect. The values keep their pin, also those of a base shader,
    /// after the parameters of the compiled effect. Unused resources had no pin before Stride 4.4 either.
    /// </summary>
    [Test]
    public void UnusedValuesKeepTheirPin()
    {
        using var effect = CreateEffect(out var metadata);

        var pins = EffectShaderNodes.GetParameters(effect, metadata)
            .Select(p => $"{p.Key.Name} {(p.Key.Type == ParameterKeyType.Value ? "value" : "resource")} {(p.IsValueParameter || p.IsResourceParameter ? "compiled" : "unused")}")
            .ToArray();

        Assert.That(pins, Is.EqualTo(new[]
        {
            "ComputeShaderBase.ThreadGroupCountGlobal value compiled",
            "EffectNodeUnused_ComputeFX.Output resource compiled",
            "EffectNodeUnusedBase.BaseUsed value compiled",
            "EffectNodeUnused_ComputeFX.Used value compiled",
            "EffectNodeUnused_ComputeFX.Unused value unused",
            "EffectNodeUnusedBase.BaseUnused value unused",
        }));
    }

    /// <summary>
    /// The pin of an unused value can be set, the effect still updates.
    /// </summary>
    [Test]
    public void PinOfAnUnusedValueCanBeSet()
    {
        using var effect = CreateEffect(out var metadata);
        var usedNames = new HashSet<string>();
        var descriptions = EffectShaderNodes.GetParameters(effect, metadata)
            .Select(p => EffectShaderNodes.CreatePinDescription(in p, usedNames, metadata))
            .ToList();
        var pins = EffectShaderNodes.CreateParameterPins(descriptions, StrideHarness.GraphicsDevice, effect.Parameters);

        pins[descriptions.FindIndex(d => d.Name == "Base Unused")].Value = new Vector3(1, 2, 3);
        pins[descriptions.FindIndex(d => d.Name == "Used")].Value = 4f;

        Assert.That(effect.UpdateEffect(StrideHarness.GraphicsDevice), Is.False, "the effect doesn't compile again");
        Assert.That(effect.Parameters.Get(new ValueParameterKey<float>("EffectNodeUnused_ComputeFX.Used")), Is.EqualTo(4f));
    }

    /// <summary>Compiles the effect of the shader like the ComputeFX node does to find its pins.</summary>
    static EffectInstance CreateEffect(out ShaderMetadata metadata)
    {
        metadata = StrideHarness.GetShaderMetadata(Shader);
        var parameters = new ParameterCollection();
        parameters.Set(ComputeShaderBaseKeys.ThreadGroupCountGlobal, Int3.One);
        parameters.Set(ComputeEffectShaderKeys.ThreadNumbers, Int3.One);
        var (effect, messages, _) = EffectShaderNodes.CreateEffectInstance("ComputeFXEffect", Shader, metadata, StrideHarness.Services, StrideHarness.GraphicsDevice, parameters);
        Assert.That(messages, Is.Empty);
        return effect;
    }
}
