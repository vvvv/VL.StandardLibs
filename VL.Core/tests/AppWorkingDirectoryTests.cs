#nullable enable

using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace VL.Core.Tests
{
    [TestFixture]
    public class AppWorkingDirectoryTests
    {
        private const string Executable = @"C:\Apps\vvvv\vvvv.exe";

        private string sharedDirectory = null!;
        private readonly List<InstanceDirectory> held = new();

        [SetUp]
        public void SetUp()
        {
            sharedDirectory = Path.Combine(Path.GetTempPath(), "VL.Core.Tests", Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var instanceDirectory in held)
                instanceDirectory.Dispose();
            held.Clear();
            Directory.Delete(sharedDirectory, recursive: true);
        }

        // Two holds in one process see each other only through the file system, as two vvvv in AppContainers do:
        // a named mutex lives in the namespace of each container, and one process takes the mutex it already holds again.
        [Test]
        public void EachFurtherInstanceTakesAFolderOfItsOwn()
        {
            Assert.That(Allocate(Executable), Is.EqualTo(sharedDirectory));
            Assert.That(Allocate(Executable), Is.EqualTo(Path.Combine(sharedDirectory, "instance-0000")));
            Assert.That(Allocate(Executable), Is.EqualTo(Path.Combine(sharedDirectory, "instance-0001")));
        }

        [Test]
        public void AReleasedDirectoryIsTakenAgainAndLeavesNoLockFile()
        {
            var first = InstanceDirectory.Allocate(sharedDirectory, Executable);
            Assert.That(Allocate(Executable), Is.EqualTo(Path.Combine(sharedDirectory, "instance-0000")));

            first.Dispose();

            Assert.That(Directory.GetFiles(sharedDirectory), Is.Empty);
            Assert.That(Allocate(Executable), Is.EqualTo(sharedDirectory));
        }

        [Test]
        public void DifferentExecutablesShareTheDirectory()
        {
            Assert.That(Allocate(Executable), Is.EqualTo(sharedDirectory));
            Assert.That(Allocate(@"C:\Apps\vvvv\vvvvc.exe"), Is.EqualTo(sharedDirectory));
        }

        // A mutex is abandoned when the thread that took it ends, and the next instance would take its directory.
        [Test]
        public void TheHoldOutlivesTheThreadThatTookIt()
        {
            string? fromThread = null;
            var thread = new Thread(() => fromThread = Allocate(Executable));
            thread.Start();
            thread.Join();

            Assert.That(fromThread, Is.EqualTo(sharedDirectory));
            Assert.That(Allocate(Executable), Is.EqualTo(Path.Combine(sharedDirectory, "instance-0000")));
        }

        private string Allocate(string executable)
        {
            var instanceDirectory = InstanceDirectory.Allocate(sharedDirectory, executable);
            lock (held)
                held.Add(instanceDirectory);
            return instanceDirectory.Path;
        }
    }
}
