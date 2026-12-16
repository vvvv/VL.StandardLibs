using NUnit.Framework;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Games;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.ComputeEffect;
using VL.Core;
using VL.Stride.Graphics;
using VL.Stride.Rendering;
using VL.Stride.Rendering.ComputeEffect;
using Buffer = Stride.Graphics.Buffer;
using ComputeShaderBaseKeys = Stride.Rendering.ComputeEffect.ComputeShaderBaseKeys;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The count an append or counter buffer carries in place of Stride's hidden counter (<see cref="BufferCounter"/>).
/// </summary>
[TestFixture]
public class BufferCounterTests : StrideTestFixture
{
    const int ElementCount = 64;

    RenderDrawContext drawContext = null!;
    GameTime previousTime = null!;

    CommandList CommandList => drawContext.CommandList;

    [SetUp]
    public void CreateDrawContext()
    {
        var services = StrideHarness.Services;
        var renderContext = RenderContext.GetShared(services);
        previousTime = renderContext.Time;
        renderContext.Time = new GameTime();
        drawContext = new RenderDrawContext(services, renderContext, services.GetSafeServiceAs<GraphicsContext>());
    }

    [TearDown]
    public void RestoreTime() => drawContext.RenderContext.Time = previousTime;

    /// <summary>An element buffer the way the VL nodes make it: description and view from CombineWithStructuredBufferTypeFlag, created by BufferExtensions.New.</summary>
    static Buffer NewBuffer(StructuredBufferType type, bool own = true)
    {
        // A buffer that isn't structured is typed
        BufferExtensions.CombineWithStructuredBufferTypeFlag(BufferFlags.ShaderResource | BufferFlags.UnorderedAccess, PixelFormat.R32_UInt, type, out var flags, out var format);
        var description = new BufferDescription(ElementCount * sizeof(uint), flags, GraphicsResourceUsage.Default) { StructureByteStride = type == StructuredBufferType.None ? 0 : sizeof(uint) };
        var buffer = BufferExtensions.New(StrideHarness.GraphicsDevice, description, new BufferViewDescription { Flags = flags, Format = format }, IntPtr.Zero);
        return own ? StrideHarness.Own(buffer) : buffer;
    }

    uint ReadCount(Buffer buffer) => buffer.GetCounter()!.GetData<uint>(CommandList)[0];

    /// <summary>Dispatches one thread group of a compute shader of the test project, its buffers bound by the names of its members.</summary>
    void Dispatch(string shader, int threadCount, params (string Member, Buffer Buffer)[] buffers)
    {
        var effect = StrideHarness.Own(new ComputeEffectShader(drawContext.RenderContext)
        {
            ShaderSourceName = shader,
            ThreadNumbers = new Int3(threadCount, 1, 1),
            ThreadGroupCounts = Int3.One,
        });
        foreach (var (member, buffer) in buffers)
            effect.Parameters.Set(new ObjectParameterKey<Buffer>($"{shader}.{member}"), buffer);
        effect.Draw(drawContext);
    }

    [Test]
    public void ThreadsAppendThroughTheCount()
    {
        var buffer = NewBuffer(StructuredBufferType.StructuredAppendBuffer);

        Dispatch("AppendThreadId_ComputeFX", ElementCount, ("Elements", buffer), ("ElementsCount", buffer.GetCounter()!));

        Assert.That(ReadCount(buffer), Is.EqualTo(ElementCount));
        Assert.That(buffer.GetData<uint>(CommandList), Is.EquivalentTo(Enumerable.Range(0, ElementCount).Select(i => (uint)i)));
    }

    [Test]
    public void ThreadsConsumeTheLastElementsThroughTheCount()
    {
        var buffer = NewBuffer(StructuredBufferType.StructuredAppendBuffer);
        buffer.SetData(CommandList, Enumerable.Range(0, ElementCount).Select(i => (uint)i).ToArray().AsSpan());
        var consumed = StrideHarness.Own(Buffer.Structured.New<uint>(StrideHarness.GraphicsDevice, 4, unorderedAccess: true));

        CommandList.ResetCounter(buffer, 10);
        Dispatch("ConsumeElements_ComputeFX", 4, ("Elements", buffer), ("ElementsCount", buffer.GetCounter()!), ("Consumed", consumed));

        Assert.That(ReadCount(buffer), Is.EqualTo(6));
        Assert.That(consumed.GetData<uint>(CommandList), Is.EquivalentTo(new uint[] { 6, 7, 8, 9 }));
    }

    /// <summary>
    /// A compute effect of a shader of the test project as the ComputeFX node makes it, with the pins of its parameters and the count pins
    /// the node binds by itself.
    /// </summary>
    (VLComputeEffectShader Effect, Dictionary<string, IVLPin> Pins, List<(IVLPin<Buffer>, IVLPin<Buffer>, ObjectParameterKey<Buffer>)> CountPins) NewComputeFX(
        string shader, int threadGroupSize, IComputeEffectDispatcher dispatcher)
    {
        var device = StrideHarness.GraphicsDevice;
        var metadata = StrideHarness.GetShaderMetadata(shader);
        var effect = StrideHarness.Own(new VLComputeEffectShader(drawContext.RenderContext, shader, EffectShaderNodes.BuildBaseMixin(shader, metadata, device, out _))
        {
            ThreadGroupSize = new Int3(threadGroupSize, 1, 1),
            Dispatcher = dispatcher,
        });

        var parameters = new ParameterCollection();
        parameters.Set(ComputeShaderBaseKeys.ThreadGroupCountGlobal, Int3.One);
        parameters.Set(ComputeEffectShaderKeys.ThreadNumbers, Int3.One);
        var (pinEffect, messages, _) = EffectShaderNodes.CreateEffectInstance("ComputeFXEffect", shader, metadata, StrideHarness.Services, device, parameters);
        using (pinEffect)
        {
            Assert.That(messages, Is.Empty);
            var usedNames = new HashSet<string>();
            var descriptions = EffectShaderNodes.GetParameters(pinEffect, metadata).Select(p => EffectShaderNodes.CreatePinDescription(in p, usedNames, metadata)).ToList();
            var pins = EffectShaderNodes.CreateParameterPins(descriptions, device, effect.Parameters);
            var countPins = EffectShaderNodes.GetCountPins(descriptions.Zip(pins).ToList());
            // by the name of the member in the shader
            return (effect, descriptions.Zip(pins).ToDictionary(x => x.First.Key.Name.Split('.')[^1], x => x.Second), countPins);
        }
    }

    void Draw(VLComputeEffectShader effect)
    {
        // like the scheduler of the app, which draws with a default view
        using var _ = drawContext.RenderContext.PushRenderViewAndRestore(new RenderView { NearClipPlane = 0.05f, FarClipPlane = 1000 });
        effect.Draw(drawContext);
        Assert.That(effect.LastError, Is.Null.Or.Empty);
    }

    [Test]
    public void IndirectDispatcherRunsTheThreadGroupsThatCoverTheCount([Values(0u, 1u, 64u, 100u)] uint count)
    {
        var counted = NewBuffer(StructuredBufferType.StructuredAppendBuffer);
        var ran = StrideHarness.Own(Buffer.Structured.New(StrideHarness.GraphicsDevice, new uint[1], unorderedAccess: true));
        var dispatcher = StrideHarness.Own(new IndirectComputeEffectDispatcher(StrideHarness.NewNodeContext("dispatcher")) { CountedBuffer = counted });
        var (effect, pins, _) = NewComputeFX("CountThreads_ComputeFX", threadGroupSize: 64, dispatcher);
        pins["Ran"].Value = ran;

        CommandList.ResetCounter(counted, count);
        Draw(effect);

        var groups = (count + 63) / 64;
        Assert.That(ran.GetData<uint>(CommandList)[0], Is.EqualTo(groups * 64));
    }

    [Test]
    public void ABufferWithoutCountOnACountedBufferInputIsReportedOnTheNodeAndNothingRuns()
    {
        var uncounted = NewBuffer(StructuredBufferType.StructuredBuffer);
        var ran = StrideHarness.Own(Buffer.Structured.New(StrideHarness.GraphicsDevice, new uint[1], unorderedAccess: true));
        var node = StrideHarness.NewNodeContext("uncounted dispatcher");
        var dispatcher = StrideHarness.Own(new IndirectComputeEffectDispatcher(node) { CountedBuffer = uncounted });
        var (effect, pins, _) = NewComputeFX("CountThreads_ComputeFX", threadGroupSize: 64, dispatcher);
        pins["Ran"].Value = ran;

        Draw(effect);

        Assert.That(ran.GetData<uint>(CommandList)[0], Is.EqualTo(0));
        Assert.That(StrideHarness.MessagesOf(node).Select(m => m.What), Has.One.Contains(nameof(StructuredBufferType.StructuredAppendBuffer)));
        dispatcher.CountedBuffer = null;
        Assert.That(StrideHarness.MessagesOf(node), Is.Empty, "the warning goes with the buffer");
    }

    [Test]
    public void CopyCounterRendererSkipsABufferWithoutCountAndSaysSo()
    {
        var uncounted = NewBuffer(StructuredBufferType.StructuredBuffer);
        var args = StrideHarness.Own(Buffer.Argument.New(StrideHarness.GraphicsDevice, new uint[] { 1, 2, 3, 4 }));
        var node = StrideHarness.NewNodeContext("copy counter");
        using var renderer = new CopyCounterRenderer(node);

        renderer.Update(input: null, uncounted, args, destinationOffsetInBytes: 4, out _, out _);
        ((IGraphicsRendererBase)renderer).Draw(drawContext);

        Assert.That(args.GetData<uint>(CommandList), Is.EqualTo(new uint[] { 1, 2, 3, 4 }));
        Assert.That(StrideHarness.MessagesOf(node).Select(m => m.What), Has.One.Contains(nameof(StructuredBufferType.StructuredAppendBuffer)));
    }

    [Test]
    public void AComputeFXNodeBindsTheCountOfABufferToItsUnconnectedCountPin()
    {
        var buffer = NewBuffer(StructuredBufferType.StructuredAppendBuffer);
        var dispatcher = new DirectComputeEffectDispatcher(StrideHarness.NewNodeContext("dispatcher"));
        var (effect, pins, countPins) = NewComputeFX("AppendThreadId_ComputeFX", threadGroupSize: ElementCount, dispatcher);
        Assert.That(countPins, Has.Count.EqualTo(1));

        // Only Elements connected: the node binds the count of its buffer
        pins["Elements"].Value = buffer;
        EffectShaderNodes.BindCounts(countPins, effect.Parameters);
        Draw(effect);
        Assert.That(ReadCount(buffer), Is.EqualTo(ElementCount));

        // A connected count pin wins
        var otherCount = StrideHarness.Own(Buffer.Structured.New(StrideHarness.GraphicsDevice, new uint[1], unorderedAccess: true));
        pins["ElementsCount"].Value = otherCount;
        EffectShaderNodes.BindCounts(countPins, effect.Parameters);
        Draw(effect);
        Assert.That(otherCount.GetData<uint>(CommandList)[0], Is.EqualTo(ElementCount));
        Assert.That(ReadCount(buffer), Is.EqualTo(ElementCount), "the count of the buffer stays");
    }

    [Test]
    public void MeshDrawIndirectTakesTheCountIntoItsSlot([Values] CountSlot slot, [Values] bool indexed)
    {
        var counted = NewBuffer(StructuredBufferType.StructuredAppendBuffer);
        CommandList.ResetCounter(counted, 7);
        var draw = new MeshDrawIndirect { DrawCount = 3, StartLocation = 2, CountedBuffer = counted, CountSlot = slot };
        if (indexed)
            draw.IndexBuffer = new IndexBufferBinding(StrideHarness.Own(Buffer.Index.New(StrideHarness.GraphicsDevice, new uint[3])), true, 3);

        using (draw)
        {
            var args = draw.GetDrawArgs(CommandList, instanceCount: 5).GetData<uint>(CommandList);

            // VertexCount or IndexCount, InstanceCount, StartVertex or StartIndex, (BaseVertex), StartInstance
            uint[] expected = slot == CountSlot.Instances ? [3, 7, 2, 0, 0] : [7, 5, 2, 0, 0];
            Assert.That(args, Is.EqualTo(expected[..(indexed ? 5 : 4)]));
        }
    }

    [Test]
    public void AnAppendOrCounterBufferHasNoHiddenCounterButACountOfItsOwn([Values(StructuredBufferType.StructuredAppendBuffer, StructuredBufferType.StructuredCounterBuffer)] StructuredBufferType type)
    {
        var buffer = NewBuffer(type);

        Assert.That(buffer.Flags, Is.EqualTo(BufferFlags.ShaderResource | BufferFlags.UnorderedAccess | BufferFlags.StructuredBuffer));
        Assert.That(buffer.ViewFlags, Is.EqualTo(BufferFlags.ShaderResource | BufferFlags.UnorderedAccess | BufferFlags.StructuredBuffer));
        var counter = buffer.GetCounter();
        Assert.That(counter, Is.Not.Null);
        Assert.That(buffer.GetCounter(), Is.SameAs(counter), "one count per buffer");
        Assert.That(counter!.Flags, Is.EqualTo(BufferFlags.ShaderResource | BufferFlags.UnorderedAccess | BufferFlags.StructuredBuffer));
        Assert.That(counter.ElementCount, Is.EqualTo(1));
        Assert.That(ReadCount(buffer), Is.EqualTo(0));
    }

    [Test]
    public void ATypedAppendOrCounterBufferHasACountOfItsOwn([Values(BufferFlags.StructuredAppendBuffer, BufferFlags.StructuredCounterBuffer)] BufferFlags type)
    {
        var buffer = StrideHarness.Own(BufferExtensions.New<uint>(StrideHarness.GraphicsDevice, ElementCount, BufferFlags.ShaderResource | type));

        Assert.That(buffer.ElementCount, Is.EqualTo(ElementCount));
        Assert.That(buffer.Flags, Is.EqualTo(BufferFlags.ShaderResource | BufferFlags.UnorderedAccess | BufferFlags.StructuredBuffer));
        Assert.That(buffer.ViewFlags, Is.EqualTo(BufferFlags.ShaderResource | BufferFlags.UnorderedAccess | BufferFlags.StructuredBuffer));
        Assert.That(buffer.GetCounter(), Is.Not.Null);
        Assert.That(ReadCount(buffer), Is.EqualTo(0));
    }

    [Test]
    public void ATypedStructuredBufferHasNoCount()
    {
        var buffer = StrideHarness.Own(BufferExtensions.New<uint>(StrideHarness.GraphicsDevice, ElementCount, BufferFlags.ShaderResource | BufferFlags.UnorderedAccess | BufferFlags.StructuredBuffer));

        Assert.That(buffer.GetCounter(), Is.Null);
    }

    [Test]
    public void OtherBuffersHaveNoCount([Values(StructuredBufferType.None, StructuredBufferType.StructuredBuffer)] StructuredBufferType type)
    {
        Assert.That(NewBuffer(type).GetCounter(), Is.Null);
    }

    [Test]
    public void ResetCounterSetsTheCount()
    {
        var buffer = NewBuffer(StructuredBufferType.StructuredAppendBuffer);

        CommandList.ResetCounter(buffer, 10);
        Assert.That(ReadCount(buffer), Is.EqualTo(10));
        CommandList.ResetCounter(buffer);
        Assert.That(ReadCount(buffer), Is.EqualTo(0));
    }

    [Test]
    public void ABufferWithoutCountIsReported()
    {
        var buffer = NewBuffer(StructuredBufferType.StructuredBuffer);
        var args = StrideHarness.Own(Buffer.Argument.New(StrideHarness.GraphicsDevice, 4 * sizeof(uint)));

        Assert.That(() => CommandList.ResetCounter(buffer), Throws.ArgumentException.With.Message.Contains(nameof(StructuredBufferType.StructuredAppendBuffer)));
        Assert.That(() => CommandList.CopyCounter(buffer, args, 0), Throws.ArgumentException.With.Message.Contains(nameof(StructuredBufferType.StructuredAppendBuffer)));
    }

    [Test]
    public void ADisposedBufferHasNoCountLeft()
    {
        // As Fuse's AppendBuffer (FrameReset) did with the buffer of the frame before: a renderer that still holds it skips it
        var buffer = NewBuffer(StructuredBufferType.StructuredAppendBuffer, own: false);
        Assert.That(buffer.HasCounter(), Is.True);
        buffer.Dispose();

        Assert.That(buffer.HasCounter(), Is.False);
        Assert.That(() => CommandList.ResetCounter(buffer), Throws.TypeOf<ObjectDisposedException>().With.Message.Contains("disposed"));
    }

    [Test]
    public void CopyCounterWritesOneSlotOfTheDestination()
    {
        var buffer = NewBuffer(StructuredBufferType.StructuredAppendBuffer);
        var args = StrideHarness.Own(Buffer.Argument.New(StrideHarness.GraphicsDevice, new uint[] { 1, 2, 3, 4 }));

        CommandList.ResetCounter(buffer, 42);
        CommandList.CopyCounter(buffer, args, destinationOffsetInBytes: sizeof(uint));

        Assert.That(args.GetData<uint>(CommandList), Is.EqualTo(new[] { 1u, 42u, 3u, 4u }));
    }

    [Test]
    public void AViewSharesTheCountOfItsBuffer_WhichGoesWithTheBuffer()
    {
        var buffer = NewBuffer(StructuredBufferType.StructuredAppendBuffer, own: false);
        var counter = buffer.GetCounter()!;
        var view = buffer.ToBufferView(new BufferViewDescription { Flags = BufferFlags.ShaderResource | BufferFlags.StructuredBuffer }, StrideHarness.GraphicsDevice);

        Assert.That(view.GetCounter(), Is.SameAs(counter));

        // The view holds a reference on the buffer: the buffer and its count are destroyed when both are released
        buffer.Dispose();
        Assert.That(counter.IsDisposed, Is.False);
        view.Dispose();
        Assert.That(counter.IsDisposed, Is.True);
    }

    [Test]
    public void ARecreatedBufferHasANewCount()
    {
        // As BufferBuilder recreates a buffer: the old one is disposed, BufferExtensions.New makes the new one
        var old = NewBuffer(StructuredBufferType.StructuredAppendBuffer, own: false);
        CommandList.ResetCounter(old, 10);
        var oldCounter = old.GetCounter()!;
        old.Dispose();

        var recreated = NewBuffer(StructuredBufferType.StructuredAppendBuffer);

        Assert.That(oldCounter.IsDisposed, Is.True);
        Assert.That(recreated.GetCounter(), Is.Not.SameAs(oldCounter));
        Assert.That(ReadCount(recreated), Is.EqualTo(0));
    }

    [Test]
    public void APooledBufferNeverHasACount()
    {
        // Stride's allocator hands a released buffer back as the same object; only BufferExtensions.New gives buffers a count
        using var allocator = new GraphicsResourceAllocator(StrideHarness.GraphicsDevice);
        var description = new BufferDescription(ElementCount * sizeof(uint), BufferFlags.StructuredAppendBuffer | BufferFlags.ShaderResource, GraphicsResourceUsage.Default) { StructureByteStride = sizeof(uint) };

        var buffer = allocator.GetTemporaryBuffer(description);
        Assert.That(buffer.GetCounter(), Is.Null);
        allocator.ReleaseReference(buffer);

        var again = allocator.GetTemporaryBuffer(description);
        Assert.That(again, Is.SameAs(buffer), "the allocator pools the buffer");
        Assert.That(again.GetCounter(), Is.Null);
        allocator.ReleaseReference(again);
    }
}