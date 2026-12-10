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
        public void AGroupEndsTheWorkWhichStillRunsWhenItIsDisposed()
        {
            var group = new BackgroundWorkGroup();
            var done = group.Begin("test: group done");
            group.Begin("test: group abandoned");
            done.Dispose();
            Assert.That(BackgroundWork.Running, Does.Not.Contain("test: group done"));
            Assert.That(BackgroundWork.Running, Does.Contain("test: group abandoned"));

            group.Dispose();
            Assert.That(BackgroundWork.Running, Does.Not.Contain("test: group abandoned"));
            Assert.That(() => group.Begin("test: group late"), Throws.TypeOf<System.ObjectDisposedException>());
            Assert.That(BackgroundWork.Running, Does.Not.Contain("test: group late"));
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
