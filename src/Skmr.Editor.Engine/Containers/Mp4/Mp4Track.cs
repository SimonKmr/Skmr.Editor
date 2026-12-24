namespace Skmr.Editor.Engine.Containers.Mp4
{
    /// <summary>
    /// Collects the positions of all samples of a track and builds its tables.
    /// </summary>
    /// <param name="timeScale">Time units per second</param>
    internal class Mp4Track(uint id, uint timeScale)
    {
        private readonly record struct Sample(long Time, uint Size, bool IsKeyFrame);

        private class Chunk(ulong offset)
        {
            public ulong Offset { get; } = offset;
            public uint SampleCount { get; set; }
        }

        private readonly List<Sample> samples = new();
        private readonly List<Chunk> chunks = new();
        private ulong nextOffset;

        public uint Id { get; } = id;
        public uint TimeScale { get; } = timeScale;
        public bool IsEmpty => samples.Count == 0;

        /// <summary>
        /// Time by which the display is delayed, so that no frame is displayed before it is decoded.
        /// Zero if all samples are stored in the order of their time.
        /// </summary>
        public long ReorderDelay => samples.Zip(GetDecodingTimes(), (x, decoding) => decoding - x.Time).DefaultIfEmpty().Max();

        public void Add(ulong offset, long time, byte[] data, bool isKeyFrame)
        {
            // Samples without gap share a chunk, but not more than one second
            if (chunks.Count == 0 || offset != nextOffset || time - samples[^(int)chunks[^1].SampleCount].Time >= TimeScale)
            {
                chunks.Add(new Chunk(offset));
            }

            chunks[^1].SampleCount++;
            nextOffset = offset + (ulong)data.Length;
            samples.Add(new Sample(time, (uint)data.Length, isKeyFrame));
        }

        /// <param name="end">Time at which the last sample ends</param>
        public void WriteSampleTable(AtomBuilder parent, long end, Action<AtomBuilder> writeSampleEntry)
        {
            parent.Atom("stbl", stbl =>
            {
                stbl.FullAtom("stsd", 0, 0, x => writeSampleEntry(x.UInt32(1)));

                WriteTable(stbl, "stts", GroupEqual(GetDurations(end)), (x, group) => x.UInt32(group.Count).UInt32(group.Value));

                var delay = ReorderDelay;
                if (delay > 0)
                {
                    var offsets = samples.Zip(GetDecodingTimes(), (x, decoding) => checked((uint)(x.Time + delay - decoding)));
                    WriteTable(stbl, "ctts", GroupEqual(offsets), (x, group) => x.UInt32(group.Count).UInt32(group.Value));
                }

                if (samples.Any(x => !x.IsKeyFrame))
                {
                    var keyFrames = Enumerable.Range(0, samples.Count).Where(i => samples[i].IsKeyFrame).ToList();
                    WriteTable(stbl, "stss", keyFrames, (x, index) => x.UInt32((uint)index + 1));
                }

                WriteSampleToChunk(stbl);

                stbl.FullAtom("stsz", 0, 0, x =>
                {
                    x.UInt32(0).UInt32((uint)samples.Count);
                    foreach (var sample in samples) x.UInt32(sample.Size);
                });

                // 32 bit offsets are sufficient for files up to 4 GB
                if (chunks[^1].Offset <= uint.MaxValue)
                {
                    WriteTable(stbl, "stco", chunks, (x, chunk) => x.UInt32((uint)chunk.Offset));
                }
                else
                {
                    WriteTable(stbl, "co64", chunks, (x, chunk) => x.UInt64(chunk.Offset));
                }
            });
        }

        private static void WriteTable<T>(AtomBuilder parent, string type, IReadOnlyCollection<T> entries, Action<AtomBuilder, T> write)
        {
            parent.FullAtom(type, 0, 0, x =>
            {
                x.UInt32((uint)entries.Count);
                foreach (var entry in entries) write(x, entry);
            });
        }

        // A sample lasts until the next one starts
        private IEnumerable<uint> GetDurations(long end)
        {
            var times = GetDecodingTimes();
            for (int i = 0; i < times.Length; i++)
            {
                var next = i + 1 < times.Length ? times[i + 1] : end;
                yield return checked((uint)(next - times[i]));
            }
        }

        // Samples are decoded in the stored order, one at each time at which a sample is displayed
        private long[] GetDecodingTimes() => samples.Select(x => x.Time).Order().ToArray();

        private static List<(uint Count, uint Value)> GroupEqual(IEnumerable<uint> values)
        {
            var result = new List<(uint Count, uint Value)>();
            foreach (var value in values)
            {
                if (result.Count > 0 && result[^1].Value == value)
                {
                    result[^1] = (result[^1].Count + 1, value);
                }
                else
                {
                    result.Add((1, value));
                }
            }
            return result;
        }

        private void WriteSampleToChunk(AtomBuilder stbl)
        {
            // Only chunks with a different number of samples than the previous one are listed
            var entries = Enumerable.Range(0, chunks.Count)
                .Where(i => i == 0 || chunks[i].SampleCount != chunks[i - 1].SampleCount)
                .ToList();

            WriteTable(stbl, "stsc", entries, (x, index) => x
                .UInt32((uint)index + 1)
                .UInt32(chunks[index].SampleCount)
                .UInt32(1));
        }
    }
}
