using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Rendering
{
    /// <summary>
    /// Keeps rendered frames in a temporary file, which is deleted together with it. Can be used by several threads.
    /// </summary>
    public sealed class FrameStore : IDisposable
    {
        private const int BlockSize = 1 << 16;

        // Every frame uses as many blocks as it needs, they do not have to be next to each other
        private record Entry(UInt128 State, int[] Blocks, int Length);

        private readonly object sync = new();
        private readonly SafeFileHandle file;
        private readonly int maximumBlocks;
        private readonly Dictionary<int, Entry> entries = [];
        private readonly Stack<int> free = [];
        private int blockCount;

        /// <summary>Changes whenever a frame is added or removed</summary>
        public int Version { get; private set; }

        public FrameStore(long maximumSize)
        {
            var path = Path.Combine(Path.GetTempPath(), $"skmr-frames-{Guid.NewGuid():N}.tmp");
            file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Delete, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
            // Is also removed after a crash then, Windows does that itself
            if (!OperatingSystem.IsWindows()) File.Delete(path);
            maximumBlocks = (int)Math.Clamp(maximumSize / BlockSize, 1, int.MaxValue);
        }

        public static long GetFreeSpace() => new DriveInfo(Path.GetTempPath()).AvailableFreeSpace;

        /// <param name="state">See <see cref="FrameStates"/>, another one means that the frame looks different now</param>
        public bool Contains(int frame, UInt128 state)
        {
            lock (sync) return entries.TryGetValue(frame, out var entry) && entry.State == state;
        }

        /// <returns>null if the frame is missing or looks different now</returns>
        public byte[]? Read(int frame, UInt128 state)
        {
            lock (sync)
            {
                if (file.IsClosed || !entries.TryGetValue(frame, out var entry) || entry.State != state) return null;
                var data = new byte[entry.Length];
                for (int i = 0; i < entry.Blocks.Length; i++)
                {
                    var part = data.AsSpan(i * BlockSize, Math.Min(BlockSize, data.Length - i * BlockSize));
                    if (RandomAccess.Read(file, part, (long)entry.Blocks[i] * BlockSize) != part.Length) return null;
                }
                return data;
            }
        }

        /// <param name="getDistance">Other frames are removed if there is not enough space, the ones with the highest distance first</param>
        /// <returns>false if all other frames are more important</returns>
        public bool Write(int frame, UInt128 state, ReadOnlySpan<byte> data, Func<int, UInt128, long> getDistance)
        {
            lock (sync)
            {
                if (file.IsClosed) return false;
                Remove(frame);
                var needed = (data.Length + BlockSize - 1) / BlockSize;
                if (!MakeSpace(needed, getDistance(frame, state), getDistance)) return false;

                var blocks = new int[needed];
                for (int i = 0; i < needed; i++) blocks[i] = free.TryPop(out var block) ? block : blockCount++;
                try
                {
                    for (int i = 0; i < needed; i++) RandomAccess.Write(file, data.Slice(i * BlockSize, Math.Min(BlockSize, data.Length - i * BlockSize)), (long)blocks[i] * BlockSize);
                }
                catch
                {
                    foreach (var block in blocks) free.Push(block);
                    throw;
                }
                entries[frame] = new(state, blocks, data.Length);
                Version++;
                return true;
            }
        }

        private bool MakeSpace(int needed, long distance, Func<int, UInt128, long> getDistance)
        {
            var available = free.Count + maximumBlocks - blockCount;
            if (available >= needed) return true;

            // Several at once, otherwise all of them would have to be sorted for each frame
            var removed = new List<int>();
            foreach (var (frame, entry) in entries.Where(x => getDistance(x.Key, x.Value.State) > distance).OrderByDescending(x => getDistance(x.Key, x.Value.State)))
            {
                removed.Add(frame);
                available += entry.Blocks.Length;
                if (available >= needed + maximumBlocks / 50) break;
            }
            if (available < needed) return false;
            foreach (var frame in removed) Remove(frame);
            return true;
        }

        private void Remove(int frame)
        {
            if (!entries.Remove(frame, out var entry)) return;
            foreach (var block in entry.Blocks) free.Push(block);
            Version++;
        }

        public void Dispose()
        {
            lock (sync) file.Dispose();
        }
    }
}
