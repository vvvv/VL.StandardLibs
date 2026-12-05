using System.Reactive.Disposables;
using NUnit.Framework;
using Stride.Core.Mathematics;
using Stride.Core.Serialization.Contents;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using VL.Stride.Rendering;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Shaders;
using VL.Stride.Shaders.ShaderFX;
using VL.Stride.Shaders.ShaderFX.Control;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// Materials through the production path (<see cref="MaterialExtensions.New"/>) and the effect of the renderer compiled for their pass, without a game.
/// </summary>
static class MaterialHarness
{
    /// <summary>
    /// The effect vvvv's renderer uses for models: the default of "Model Effect Name" in VL.Stride.Engine.vl.
    /// </summary>
    public const string ModelEffect = MaterialExtensions.ModelEffectName;

    /// <summary>
    /// A material with a white diffuse color and the given emissive feature. <paramref name="drawBothSides"/> switches culling off, which makes Stride generate two passes
    /// more for some features (4 passes for thin glass instead of 2): only the render tests use it, so that the quad is drawn whatever its winding.
    /// </summary>
    public static MaterialDescriptor NewDescriptor(IMaterialEmissiveFeature? emissive = null, IComputeColor? diffuse = null, bool drawBothSides = false)
    {
        var descriptor = new MaterialDescriptor();
        if (drawBothSides)
            descriptor.Attributes.CullMode = CullMode.None;
        descriptor.Attributes.Diffuse = new MaterialDiffuseMapFeature(diffuse ?? new ComputeColor(Color.White));
        descriptor.Attributes.DiffuseModel = new MaterialDiffuseLambertModelFeature();
        descriptor.Attributes.Emissive = emissive;
        return descriptor;
    }

    public static Material CreateMaterial(MaterialDescriptor descriptor, CompositeDisposable? subscriptions = null)
    {
        var content = StrideHarness.Services.GetService<ContentManager>();
        return MaterialExtensions.New(StrideHarness.GraphicsDevice, descriptor, content, subscriptions ?? new CompositeDisposable());
    }

    /// <summary>
    /// Compiles the effect for the pass the way the renderer does it: the permutation parameters come from the parameters of the pass.
    /// The effect gets a copy so that the parameters of the pass stay as <see cref="MaterialExtensions.New"/> left them.
    /// </summary>
    public static EffectInstance CompileEffect(MaterialPass pass)
    {
        var effect = StrideHarness.Own(new DynamicEffectInstance(ModelEffect, new ParameterCollection(pass.Parameters)));
        effect.Initialize(StrideHarness.Services);
        effect.UpdateEffect(StrideHarness.GraphicsDevice);
        Assert.That(effect.Effect, Is.Not.Null, "the effect " + ModelEffect + " did not compile");
        return effect;
    }

    /// <summary>The mixin tree of the model effect for the pass, with the shader sources of the pass by reference.</summary>
    public static ShaderMixinSource GenerateEffectMixin(MaterialPass pass) => ShaderGraph.GenerateEffectMixin(ModelEffect, pass.Parameters);

    /// <summary>
    /// What a ShaderFX value becomes when it is plugged into a Stride material input: the same conversion as <c>ComputeColorPin</c> of the node factory
    /// (<c>GetValueToOriginal</c>, which is protected and needs a node of the factory to be created).
    /// </summary>
    public static IComputeColor ToComputeColor(SetVar<Color4> value)
    {
        var getter = ShaderFXUtils.GetVarValue(value);
        var graph = ShaderGraph.BuildFinalShaderGraph(getter);
        return new Float4ToComputeColor<Color4>(new Do<Color4>(graph, getter));
    }

    /// <summary>
    /// What a ShaderFX float becomes when it is plugged into a scalar input of a material: the conversion of <c>ComputeScalarPin</c> of the node factory.
    /// </summary>
    public static IComputeScalar ToComputeScalar(SetVar<float> value)
    {
        var getter = ShaderFXUtils.GetVarValue(value);
        var graph = ShaderGraph.BuildFinalShaderGraph(getter);
        return new FloatToComputeFloat(new Do<float>(graph, getter));
    }

    /// <summary>
    /// The composition paths (in the notation of Stride's keys, like <c>.Surface.layers[0]</c>) at which the source is found by reference in the tree.
    /// </summary>
    public static List<string> FindPaths(ShaderSource root, ShaderSource target)
    {
        var result = new List<string>();
        Walk(root, "");
        return result;

        void Walk(ShaderSource source, string path)
        {
            if (ReferenceEquals(source, target))
                result.Add(path);
            if (source is ShaderMixinSource mixin)
            {
                foreach (var m in mixin.Mixins)
                    Walk(m, path);
                foreach (var (name, composition) in mixin.Compositions)
                {
                    if (composition is ShaderArraySource array)
                    {
                        for (int i = 0; i < array.Values.Count; i++)
                            Walk(array.Values[i], $".{name}[{i}]{path}");
                    }
                    else
                        Walk(composition, $".{name}{path}");
                }
            }
        }
    }

    /// <summary>
    /// Every place of the source in the shader sources of the parameters of the pass (by reference), as the composition path in Stride's notation.
    /// </summary>
    public static List<string> FindPaths(MaterialPass pass, ShaderSource target)
    {
        var result = new List<string>();
        foreach (var info in pass.Parameters.ParameterKeyInfos)
        {
            if (info.Key.PropertyType == typeof(ShaderSource) && pass.Parameters.GetObject(info.Key) is ShaderSource root)
                result.AddRange(FindPaths(root, target).Select(p => info.Key.Name + ": " + p));
        }
        return result;
    }

    /// <summary>
    /// Whether the variable with the key is a member of the constant buffer <c>PerMaterial</c> of the compiled effect. <c>MaterialRenderFeature</c> only copies
    /// that buffer (and the resources of the group <c>PerMaterial</c>) from the parameters of the pass to the GPU: a variable anywhere else (<c>Globals</c>) is never uploaded.
    /// </summary>
    public static bool IsInPerMaterialConstantBuffer(EffectInstance effect, string keyName)
        => effect.Effect.Bytecode.Reflection.ConstantBuffers
            .Any(cb => cb.Name == "PerMaterial" && cb.Members.Any(m => m.KeyInfo.KeyName == keyName));

    /// <summary>
    /// The one assertion on what a pass uploads for a variable of a ShaderFX shader: the key the compiled effect reads is a member of <c>PerMaterial</c>
    /// (see <see cref="IsInPerMaterialConstantBuffer"/>) and the parameters of the pass hold the expected value under it.
    /// </summary>
    public static void AssertUploaded(EffectInstance effect, string key, object? actual, object? expected)
    {
        Assert.That(IsInPerMaterialConstantBuffer(effect, key), Is.True, $"{key} is no member of the constant buffer PerMaterial of the effect, the renderer never uploads it");
        Assert.That(actual, Is.EqualTo(expected), key);
    }
}
