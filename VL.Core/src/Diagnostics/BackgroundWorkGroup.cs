#nullable enable
using System;
using System.Collections.Generic;

namespace VL.Core.Diagnostics
{
    /// <summary>
    /// The background work of an owner, which ends when the owner goes even if the code that does it never goes on: work begun through
    /// the group (<see cref="Begin"/>) ends when its handle is disposed or when the group is. For example the asset builds of a Stride
    /// game run as its scripts: when the game goes, Stride drops their microthreads where they wait, so they never dispose their work.
    /// </summary>
    public sealed class BackgroundWorkGroup : IDisposable
    {
        private readonly HashSet<Work> running = new();
        private bool disposed;

        /// <summary>
        /// Marks work as running (<see cref="BackgroundWork.Begin"/>) until the returned object or the group is disposed.
        /// </summary>
        /// <param name="description">What runs, in a few words, for example "building asset Textures/Wood".</param>
        public IDisposable Begin(string description)
        {
            lock (running)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var work = new Work(this, BackgroundWork.Begin(description));
                running.Add(work);
                return work;
            }
        }

        /// <summary>Ends the work of the group which still runs.</summary>
        public void Dispose()
        {
            Work[] stillRunning;
            lock (running)
            {
                disposed = true;
                stillRunning = [.. running];
            }
            foreach (var work in stillRunning)
                work.Dispose();
        }

        private sealed class Work(BackgroundWorkGroup group, IDisposable work) : IDisposable
        {
            public void Dispose()
            {
                lock (group.running)
                    group.running.Remove(this);
                work.Dispose();
            }
        }
    }
}
