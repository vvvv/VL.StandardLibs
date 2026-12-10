#nullable enable
using System.Linq;
using NUnit.Framework;
using VL.Core.Diagnostics;

namespace VL.Core.Tests
{
    [TestFixture]
    public class BackgroundWorkTests
    {
        [Test]
        public void WorkRunsUntilItIsDisposed()
        {
            var first = BackgroundWork.Begin("test: first");
            var second = BackgroundWork.Begin("test: second");
            Assert.That(BackgroundWork.Running, Is.SupersetOf(new[] { "test: first", "test: second" }));

            first.Dispose();
            Assert.That(BackgroundWork.Running, Does.Not.Contain("test: first"));
            Assert.That(BackgroundWork.Running, Does.Contain("test: second"));

            second.Dispose();
            second.Dispose();
            Assert.That(BackgroundWork.Running, Does.Not.Contain("test: second"));
        }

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

        [Test]
        public void TheSameDescriptionCountsOncePerBegin()
        {
            var first = BackgroundWork.Begin("test: same");
            var second = BackgroundWork.Begin("test: same");

            first.Dispose();

            Assert.That(BackgroundWork.Running.Count(d => d == "test: same"), Is.EqualTo(1));
            second.Dispose();
        }
    }
}
