using NUnit.Framework;
using Stride.Graphics;

namespace VL.Stride.Runtime.Tests;

public class InternalGraphicsExtensionsTests
{
    [Test]
    public void TheForcedPresentIntervalOfStrideIsReached()
    {
        // As VLGame does with --no-vsync: every presenter of the device reads it. The key is a private field of Stride's GraphicsPresenter
        // (InternalGraphicsExtensions): a Stride which renamed it fails here
        var device = StrideHarness.GraphicsDevice;
        device.Tags.Set(GraphicsPresenter.ForcedPresentInterval, PresentInterval.Immediate);
        try
        {
            Assert.That(device.Tags.Get(GraphicsPresenter.ForcedPresentInterval), Is.EqualTo(PresentInterval.Immediate));
        }
        finally
        {
            device.Tags.Remove(GraphicsPresenter.ForcedPresentInterval);
        }
    }
}
