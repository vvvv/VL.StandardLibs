using System.Reactive.Disposables;
using NUnit.Framework;
using Stride.Core.Mathematics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using VL.Core;
using VL.Lang;
using VL.Stride.Rendering;
using VL.Stride.Rendering.Materials;
using VL.Stride.Shaders.ShaderFX;
using VL.Stride.Shaders.ShaderFX.Control;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// A ShaderFX node used by the material system warns about its variables which the renderer doesn't upload (they are not declared in <c>cbuffer PerMaterial</c> /
/// <c>rgroup PerMaterial</c>), and only then: graphs of TextureFX, draw and compute effects upload everything.
/// </summary>
[TestFixture]
public class MaterialWarningTests : StrideTestFixture
{
    const string PlainShader = "ShaderFXColor_Plain_ShaderFX";

    static IReadOnlyList<Message> MessagesOf(NodeContext node) => StrideHarness.MessagesOf(node);

    static MaterialDescriptor EmissiveDescriptor(ShaderFXInstance<Color4> node) =>
        MaterialHarness.NewDescriptor(new MaterialEmissiveMapFeature(MaterialHarness.ToComputeColor(node.Output)), drawBothSides: true);

    [TestCase(PlainShader, "variable MyColor of this shader gets no value", TestName = "Plain")]
    [TestCase("ShaderFXColor_Stage_ShaderFX", "variable MyColor of this shader gets no value", TestName = "Stage")]
    [TestCase("ShaderFXColorWithInt_MixedGroup_ShaderFX", "variable MyInt of this shader gets no value", TestName = "OnlyTheVariableOutsideTheGroupIsNamed")]
    [TestCase("ShaderFXColorWithInt_Plain_ShaderFX", "variables MyColor, MyInt of this shader get no value", TestName = "SeveralVariables")]
    [TestCase("ShaderFXColorTexture_Plain_ShaderFX", "variables MyTexture, MySampler of this shader get no value", TestName = "TexturesAndSamplers")]
    [TestCase("ShaderFXColorTexture_InCBuffer_ShaderFX", "variables MyTexture, MySampler of this shader get no value", TestName = "TexturesInCBufferPerMaterial")]
    public void VariablesOutsideTheGroup_Warn(string shader, string expectedText)
    {
        var context = StrideHarness.NewNodeContext(shader);
        var node = new ShaderFXInstance<Color4>(shader, context);
        MaterialHarness.CreateMaterial(EmissiveDescriptor(node));

        var message = MessagesOf(context).Single();
        Assert.That(message.Severity, Is.EqualTo(MessageSeverity.Warning));
        Assert.That(message.What, Does.Contain(expectedText).And.Contain("cbuffer PerMaterial").And.Contain("rgroup PerMaterial"));
    }

    [TestCase("ShaderFXColor_PerMaterial_ShaderFX")]
    [TestCase("ShaderFXColorTexture_RGroup_ShaderFX")]
    [TestCase("ShaderFXColorEnumTint_PerMaterial_ShaderFX")]
    [TestCase("ShaderFXColorWithInt_PerMaterial_ShaderFX")]
    public void VariablesInTheGroup_GiveNoWarning(string shader)
    {
        var context = StrideHarness.NewNodeContext("inGroup_" + shader);
        var node = new ShaderFXInstance<Color4>(shader, context);
        MaterialHarness.CreateMaterial(EmissiveDescriptor(node));
        Assert.That(MessagesOf(context), Is.Empty);
    }

    [Test]
    public void ExtensionsOfTheMaterial_WarnToo()
    {
        var context = StrideHarness.NewNodeContext("extension");
        var node = new ShaderFXExtensionInstance("ShaderFXExtension_Plain_ShaderFX", context);
        MaterialHarness.CreateMaterial(MaterialHarness.NewDescriptor(new VLMaterialEmissiveFeature { MaterialExtension = node.Output }));
        Assert.That(MessagesOf(context).Single().What, Does.Contain("variables MyColor, MyInt of this shader get no value"));
    }

    /// <summary>The same shader in a TextureFX graph: that effect uploads every buffer, there is nothing to warn about.</summary>
    [Test]
    public void TheSameNodeInATextureFXGraph_GivesNoWarning()
    {
        var context = StrideHarness.NewNodeContext("textureFX");
        var node = new ShaderFXInstance<Vector4>(ShaderFXGraphs.PlainShader, context);
        var value = node.Output.GetVarValue();
        StrideHarness.Own(ShaderGraph.ComposeShader(StrideHarness.GraphicsDevice, new Do<Vector4>(ShaderGraph.BuildFinalShaderGraph(value), value)));
        Assert.That(MessagesOf(context), Is.Empty);
    }

    [Test]
    public void TheSameNodeInADrawGraph_GivesNoWarning()
    {
        var context = StrideHarness.NewNodeContext("draw");
        var node = new ShaderFXInstance<Color4>(PlainShader, context);
        ComposeDrawGraph(node);
        Assert.That(MessagesOf(context), Is.Empty);
    }

    [Test]
    public void TheSameNodeInAComputeGraph_GivesNoWarning()
    {
        var context = StrideHarness.NewNodeContext("compute");
        var node = new ShaderFXInstance<Vector4>(ShaderFXGraphs.PlainShader, context);
        var buffer = StrideHarness.Own(global::Stride.Graphics.Buffer.Structured.New<Vector4>(StrideHarness.GraphicsDevice, 1, isUnorderedAccess: true));
        var setItem = new SetItemRWBuffer<Vector4>(new DeclBuffer { Resource = buffer }, node.Output.GetVarValue(), new ComputeValue<uint>());
        StrideHarness.Own(ShaderGraph.ComposeComputeShader(StrideHarness.GraphicsDevice, StrideHarness.Services, ShaderGraph.BuildFinalShaderGraph(setItem)));
        Assert.That(MessagesOf(context), Is.Empty);
    }

    [Test]
    public void TheSameNodeInACompositionPinOfAnEffectNode_GivesNoWarning()
    {
        var context = StrideHarness.NewNodeContext("compositionPin");
        ShaderFXGraphs.ComposeEffectNodeEffect(ShaderFXGraphs.PlainShader, out _, out _, context);
        Assert.That(MessagesOf(context), Is.Empty);
    }

    static void ComposeDrawGraph(ShaderFXInstance<Color4> pixelNode)
    {
        var vertex = new ShaderFXInstance<Vector4>(ShaderFXGraphs.PlainShader);
        var pixel = pixelNode.Output.GetVarValue();
        var vertexValue = vertex.Output.GetVarValue();
        StrideHarness.Own(ShaderGraph.ComposeDrawShader(StrideHarness.GraphicsDevice,
            new Do<Vector4>(ShaderGraph.BuildFinalShaderGraph(vertexValue), vertexValue),
            new Do<Color4>(ShaderGraph.BuildFinalShaderGraph(pixel), pixel)));
    }

    /// <summary>A node used in a graph and in a material gets the warning of the material.</summary>
    [Test]
    public void ANodeUsedInADrawGraphAndInAMaterial_Warns()
    {
        var context = StrideHarness.NewNodeContext("graphAndMaterial");
        var node = new ShaderFXInstance<Color4>(PlainShader, context);
        ComposeDrawGraph(node);
        Assert.That(MessagesOf(context), Is.Empty);

        MaterialHarness.CreateMaterial(EmissiveDescriptor(node));
        Assert.That(MessagesOf(context), Has.Count.EqualTo(1));
    }

    /// <summary>The node is used twice in one material (two inputs): one warning.</summary>
    [Test]
    public void ANodeUsedTwiceInOneMaterial_WarnsOnce()
    {
        var context = StrideHarness.NewNodeContext("twice");
        var node = new ShaderFXInstance<Color4>(PlainShader, context);
        var descriptor = MaterialHarness.NewDescriptor(new MaterialEmissiveMapFeature(MaterialHarness.ToComputeColor(node.Output)), MaterialHarness.ToComputeColor(node.Output), drawBothSides: true);
        MaterialHarness.CreateMaterial(descriptor);
        Assert.That(MessagesOf(context), Has.Count.EqualTo(1));
    }

    /// <summary>
    /// A material with two passes generates the node twice: one warning for the node. Thin glass makes two passes (transmittance and reflectance) with the default
    /// culling, which is why the descriptor doesn't draw both sides: that makes Stride generate two passes more (4 with <c>CullMode.None</c>).
    /// </summary>
    [Test]
    public void SeveralPasses_WarnOnce()
    {
        var context = StrideHarness.NewNodeContext("passes");
        var node = new ShaderFXExtensionInstance("ShaderFXPixelAddition_Plain_ShaderFX", context);
        var descriptor = MaterialHarness.NewDescriptor(new VLMaterialEmissiveFeature { PixelAddition = node.Output });
        descriptor.Attributes.Specular = new MaterialMetalnessMapFeature(new ComputeFloat(0));
        descriptor.Attributes.SpecularModel = new MaterialSpecularThinGlassModelFeature();
        var material = MaterialHarness.CreateMaterial(descriptor);
        Assert.That(material.Passes, Has.Count.EqualTo(2));
        Assert.That(node.ParameterCollections, Has.Count.EqualTo(2), "generated once per pass");
        Assert.That(MessagesOf(context), Has.Count.EqualTo(1));
    }

    [Test]
    public void DisposingTheSubscriptionsOfTheMaterial_RemovesTheWarning()
    {
        var context = StrideHarness.NewNodeContext("dispose");
        var node = new ShaderFXInstance<Color4>(PlainShader, context);
        var subscriptions = new CompositeDisposable();
        MaterialHarness.CreateMaterial(EmissiveDescriptor(node), subscriptions);
        Assert.That(MessagesOf(context), Has.Count.EqualTo(1));

        subscriptions.Dispose();
        Assert.That(MessagesOf(context), Is.Empty);
    }

    /// <summary>The node is created without a node context (not from a patch): nothing to put the warning on.</summary>
    [Test]
    public void ANodeWithoutNodeContext_GivesNoWarning()
    {
        var before = StrideHarness.Messages.Count;
        var node = new ShaderFXInstance<Color4>(PlainShader);
        MaterialHarness.CreateMaterial(EmissiveDescriptor(node));
        Assert.That(StrideHarness.Messages.Count, Is.EqualTo(before));
    }

    /// <summary>A material without ShaderFX nodes: nothing registered, no tree of the effect is generated, no message.</summary>
    [Test]
    public void AMaterialWithoutShaderFXNodes_RegistersNothing()
    {
        var context = ShaderGraph.NewShaderGeneratorContext(StrideHarness.GraphicsDevice, new ParameterCollection(), new CompositeDisposable());
        Assert.That(context.GetRegisteredNodes(), Is.Empty);

        var before = StrideHarness.Messages.Count;
        MaterialHarness.CreateMaterial(MaterialHarness.NewDescriptor(new MaterialEmissiveMapFeature(new ComputeColor(Color.White)), drawBothSides: true));
        Assert.That(StrideHarness.Messages.Count, Is.EqualTo(before));
    }

    /// <summary>Every generation of a ShaderFX node registers, also if none of its pins has a composition path (a stage variable).</summary>
    [Test]
    public void EveryShaderFXNodeRegistersWhenItGenerates()
    {
        var context = ShaderGraph.NewShaderGeneratorContext(StrideHarness.GraphicsDevice, new ParameterCollection(), new CompositeDisposable());
        var node = new ShaderFXInstance<Color4>("ShaderFXColor_Stage_ShaderFX");
        node.Output.GenerateShaderSource(context, new MaterialComputeColorKeys(MaterialKeys.DiffuseMap, MaterialKeys.DiffuseValue, Color.White));
        Assert.That(context.GetRegisteredNodes(), Is.Not.Empty);
    }
}
