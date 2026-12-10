#nullable enable
using NUnit.Framework;
using VL.Core.Diagnostics;

namespace VL.Core.Tests
{
    [TestFixture]
    public class CapturableWindowsTests
    {
        [Test]
        public void AWindowIsCapturableUntilItsRegistrationIsDisposed()
        {
            var window = new Window();
            var registration = CapturableWindows.Register(window);
            Assert.That(CapturableWindows.All, Does.Contain(window));

            registration.Dispose();
            Assert.That(CapturableWindows.All, Does.Not.Contain(window));
        }

        sealed class Window : ICapturableWindow
        {
            public string Title => "test";

            public System.Threading.Tasks.Task<byte[]?> CapturePngAsync(System.Threading.CancellationToken cancellationToken) =>
                System.Threading.Tasks.Task.FromResult<byte[]?>(null);
        }
    }
}