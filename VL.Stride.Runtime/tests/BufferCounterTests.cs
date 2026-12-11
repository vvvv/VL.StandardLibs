using NUnit.Framework;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.ComputeEffect;
using VL.Stride.Graphics;
using Buffer = Stride.Graphics.Buffer;

namespace VL.Stride.Runtime.Tests;

/// <summary>
/// The count an append or counter buffer carries in place of Stride's hidden counter (<see cref="BufferCounter"/>).
/// </summary>
[TestFixture]
public class BufferCounterTests : StrideTestFixture
{
    const int ElementCount = 64;

    RenderDrawContext drawContext = null!;

    CommandList CommandList => drawContext.CommandList;

    [SetUp]
    public void CreateDrawContext()
    {
        var services = StrideHarness.Services;
        drawContext = new RenderDrawContext(services, RenderContext.GetShared(services), services.GetSafeServiceAs<GraphicsContext>());
    }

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