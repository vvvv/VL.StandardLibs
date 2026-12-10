#nullable enable
using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

namespace VL.Core.Diagnostics
{
    /// <summary>
    /// Work which a library does in the background for the running patches, such as building the assets a patch loads. A program which
    /// drives the editor (its automation mode) waits until no such work runs before it looks at a patch: the patch isn't done until its
    /// work is.
    /// </summary>
    public static class BackgroundWork
    {
        private static ImmutableList<Work> running = ImmutableList<Work>.Empty;

        /// <summary>
        /// Marks work as running until the returned object is disposed.
        /// </summary>
        /// <param name="description">What runs, in a few words, for example "building asset Textures/Wood".</param>
        public static IDisposable Begin(string description)
        {
            var work = new Work(description);
            ImmutableInterlocked.Update(ref running, (list, w) => list.Add(w), work);
            return work;
        }

        /// <summary>
        /// The descriptions of the work which runs now, in the order it began.
        /// </summary>
        public static ImmutableArray<string> Running => running.Select(w => w.Description).ToImmutableArray();

        private sealed class Work(string description) : IDisposable
        {
            public string Description { get; } = description;

            public void Dispose() => ImmutableInterlocked.Update(ref running, (list, w) => list.Remove(w), this);
        }
    }
}
