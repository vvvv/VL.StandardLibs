using NUnit.Framework;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Games;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Shaders;
using VL.Core;
using VL.Stride;
using VL.Stride.Rendering;
using VL.Stride.Shaders.ShaderFX;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// An instance of a ShaderFX shader which derives from the shader interface <c>ISdf</c>, as the node factory builds it: pins and output are made by
/// the production code of <c>EffectShaderNodes</c>.
/// </summary>
sealed class SdfInstance
{
    readonly ShaderFXPins pins;
    readonly Func<ISdf?> getOutput;

    public SdfInstance(string shaderName)
    {
        pins = new ShaderFXPins(shaderName);
        var state = new EffectShaderNodes.ShaderFXNodeState(shaderName, null, pins.Descriptions, pins.All);
        getOutput = EffectShaderNodes.CreateOutputGetter<ISdf, VoidOrUnknown>(state, pins.All);
    }

    public ISdf Output => getOutput()!;

    /// <summary>The output as compute node, which the composition pins of a host take.</summary>
    public IComputeNode Node => (IComputeNode)Output;

    public void Set(string variable, object value) => pins[variable].Value = value;

    public void Connect(string composition, SdfInstance input) => pins[composition].Value = input.Node;
}

/// <summary>
/// Shaders which derive from <c>ISdf</c> and shaders which compose it, drawn by a TextureFX host (<c>compose ISdf Input</c>) and read back: white where the
/// distance is not positive. The target is 8 pixels wide, the pixel of column x is at x = (x + 0.5) / 4 - 1 of the shader (the tests only use
/// positions on the x axis, so it doesn't matter which way y points).
/// </summary>
[TestFixture]
public class ShaderInterfaceTests : StrideTestFixture
{
    const int Size = 8;
    const string Host = "ShaderSdfHost_TextureFX";
    const string DiskPlain = "ShaderSdfDiskPlain_ShaderFX";
    const string DiskPerUpdate = "ShaderSdfDiskPerUpdate_ShaderFX";
    const string Union = "ShaderSdfUnion_ShaderFX";
    const string Intersect = "ShaderSdfIntersect_ShaderFX";

    RenderContext renderContext = null!;
    GameTime previousTime = null!;
    RenderDrawContext drawContext = null!;
    Texture target = null!;

    [SetUp]
    public void SetUp()
    {
        var services = StrideHarness.Services;
        renderContext = RenderContext.GetShared(services);
        previousTime = renderContext.Time;
        renderContext.Time = new GameTime();
        drawContext = new RenderDrawContext(services, renderContext, services.GetSafeServiceAs<GraphicsContext>());
        target = StrideHarness.Own(Texture.New2D(StrideHarness.GraphicsDevice, Size, Size, PixelFormat.R32G32B32A32_Float, TextureFlags.RenderTarget | TextureFlags.ShaderResource));
    }

    [TearDown]
    public void TearDown() => renderContext.Time = previousTime;

    static string Disk(bool plain) => plain ? DiskPlain : DiskPerUpdate;

    static SdfInstance NewDisk(bool plain, float x, float radius)
    {
        var disk = new SdfInstance(Disk(plain));
        disk.Set("center", new Vector2(x, 0));
        disk.Set("radius", radius);
        return disk;
    }

    /// <summary>Draws the host with the sdf in its composition pin, returns one row of the target (the values of the red channel).</summary>
    float[] Draw(SdfInstance sdf) => Draw(ShaderFXGraphs.ComposeEffectNodeEffect(Host, new() { ["Shape"] = sdf.Node }));

    float[] Draw(TextureFXEffect effect)
    {
        effect.SetOutput(target);
        effect.Draw(drawContext);
        drawContext.ResourceGroupAllocator.Flush();
        var pixels = target.GetData<Vector4>(drawContext.CommandList);
        return Enumerable.Range(0, Size).Select(x => pixels[(Size / 2) * Size + x].X).ToArray();
    }

    static string Row(float[] row) => string.Concat(row.Select(v => v > 0.5f ? '#' : '.'));

    /// <summary>One character per column, <c>#</c> inside the shape.</summary>
    static void AssertRow(float[] row, string expected, string message) => Assert.That(Row(row), Is.EqualTo(expected), message);

    [Test]
    public void ISdfShader_HasTheOutputTypeOfTheInterface()
    {
        var metadata = StrideHarness.GetShaderMetadata(DiskPlain);
        Assert.That(metadata.GetShaderFXOutputType(out _), Is.EqualTo(typeof(ISdf)));
        Assert.That(new SdfInstance(DiskPlain).Output, Is.InstanceOf<ISdf>().And.InstanceOf<IComputeNode>());
    }

    /// <summary>The uniforms of the disk in <c>cbuffer PerUpdate</c> and the plain ones (the form which the user found dead), changed after the first draw.</summary>
    [Test]
    public void Disk_PinsReachTheShader([Values] bool plain)
    {
        var disk = NewDisk(plain, 0, 0.5f);
        var effect = ShaderFXGraphs.ComposeEffectNodeEffect(Host, new() { ["Shape"] = disk.Node });

        AssertRow(Draw(effect), "..####..", "center 0, radius 0.5");

        disk.Set("center", new Vector2(0.75f, 0));
        disk.Set("radius", 0.2f);
        AssertRow(Draw(effect), "......##", "center 0.75, radius 0.2");
    }

    [Test]
    public void Disk_DefaultsReachTheShader([Values] bool plain)
    {
        // radius 1, center 0 (the defaults of the shader)
        AssertRow(Draw(new SdfInstance(Disk(plain))), "########", "defaults");
    }

    [Test]
    public void Union_EachInstanceHasItsOwnValues([Values] bool plain)
    {
        var union = new SdfInstance(Union);
        union.Connect("InputA", NewDisk(plain, -0.5f, 0.25f));
        union.Connect("InputB", NewDisk(plain, 0.5f, 0.25f));
        AssertRow(Draw(union), ".##..##.", "two disks");
    }

    [Test]
    public void Intersect_EachInstanceHasItsOwnValues([Values] bool plain)
    {
        var intersect = new SdfInstance(Intersect);
        intersect.Connect("InputA", NewDisk(plain, -0.2f, 0.5f));
        intersect.Connect("InputB", NewDisk(plain, 0.2f, 0.5f));
        AssertRow(Draw(intersect), "...##...", "overlap of two disks");
    }

    [Test]
    public void UnionOfUnions_EachInstanceHasItsOwnValues([Values] bool plain)
    {
        var inner = new SdfInstance(Union);
        inner.Connect("InputA", NewDisk(plain, -0.75f, 0.2f));
        inner.Connect("InputB", NewDisk(plain, -0.25f, 0.2f));
        var outer = new SdfInstance(Union);
        outer.Connect("InputA", inner);
        outer.Connect("InputB", NewDisk(plain, 0.75f, 0.2f));
        AssertRow(Draw(outer), "####..##", "three disks");
    }
}
