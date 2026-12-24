using Skmr.Editor.Engine.Bitstreams.AV1;
using System.Buffers.Binary;

namespace Skmr.Editor.Engine.Containers.Mp4
{
    /// <summary>
    /// Writes a single AV1 video track to an MP4 file. Without any frames the file stays empty.
    /// </summary>
    public class Mp4Writer : VideoContainerWriter
    {
        //https://aomediacodec.github.io/av1-isobmff/
        private const int TrackId = 1;
        private const int MediaDataHeaderSize = 16;

        private readonly record struct Sample(long Timestamp, uint Size);

        private readonly List<Sample> samples = new();
        private readonly List<uint> keyFrames = new();
        private readonly List<ulong> chunkOffsets = new();
        private readonly int samplesPerChunk;
        private readonly long start;
        private long mediaDataStart;
        private TemporalUnit? firstUnit;

        public Mp4Writer(Stream stream, int width, int height, int fpsNumerator, int fpsDenominator = 1)
            : base(stream, width, height, fpsNumerator, fpsDenominator)
        {
            start = stream.Position;

            // About one second per chunk
            samplesPerChunk = (int)Math.Max(1, FpsNumerator / FpsDenominator);
        }

        protected override void AppendFrame(long timestamp, ReadOnlySpan<byte> data)
        {
            var unit = new TemporalUnit(data);

            if (firstUnit is null)
            {
                if (!unit.IsKeyFrame)
                {
                    throw new InvalidDataException("The first frame has to be an AV1 key frame");
                }

                firstUnit = unit;
                WriteFileStart();
            }

            if (samples.Count % samplesPerChunk == 0)
            {
                chunkOffsets.Add((ulong)(Stream.Position - start));
            }

            Stream.Write(unit.Data);
            samples.Add(new Sample(timestamp, (uint)unit.Data.Length));

            if (unit.IsKeyFrame)
            {
                keyFrames.Add((uint)samples.Count); // counted from 1
            }
        }

        private void WriteFileStart()
        {
            var builder = new AtomBuilder();
            builder.Atom("ftyp", x => x.Text("isom").UInt32(512).Text("isom").Text("iso2").Text("av01").Text("mp41"));
            Stream.Write(builder.ToArray());

            // A size of 1 means that the 64 bit size follows, it is filled in at the end
            mediaDataStart = Stream.Position;
            Stream.Write(new AtomBuilder().UInt32(1).Text("mdat").UInt64(0).ToArray());
        }

        protected override void Complete()
        {
            if (firstUnit is null) return;

            var end = Stream.Position;
            Span<byte> size = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(size, end - mediaDataStart);
            Stream.Position = mediaDataStart + MediaDataHeaderSize - size.Length;
            Stream.Write(size);
            Stream.Position = end;

            Stream.Write(CreateMovie(firstUnit));
        }

        private byte[] CreateMovie(TemporalUnit unit)
        {
            // Movie and media use the same time scale: one frame lasts FpsDenominator units
            var duration = (ulong)(LastTimestamp + 1) * FpsDenominator;

            var builder = new AtomBuilder();
            builder.Atom("moov", moov => moov
                .FullAtom("mvhd", TimeVersion(duration), 0, x => WriteTimes(x, duration)
                    .UInt32(0x00010000) // rate 1.0
                    .UInt16(0x0100) // volume 1.0
                    .Zeros(10)
                    .Bytes(IdentityMatrix)
                    .Zeros(24)
                    .UInt32(TrackId + 1))
                .Atom("trak", trak => trak
                    .FullAtom("tkhd", TimeVersion(duration), 3, x => WriteTrackTimes(x, duration) // enabled, in movie
                        .Zeros(16)
                        .Bytes(IdentityMatrix)
                        .UInt32((uint)Width << 16)
                        .UInt32((uint)Height << 16))
                    .Atom("mdia", mdia => mdia
                        .FullAtom("mdhd", TimeVersion(duration), 0, x => WriteTimes(x, duration)
                            .UInt16(0x55C4) // language "und"
                            .UInt16(0))
                        .FullAtom("hdlr", 0, 0, x => x
                            .UInt32(0)
                            .Text("vide")
                            .Zeros(12)
                            .Text("VideoHandler\0"))
                        .Atom("minf", minf => minf
                            .FullAtom("vmhd", 0, 1, x => x.Zeros(8))
                            .Atom("dinf", dinf => dinf
                                .FullAtom("dref", 0, 0, x => x
                                    .UInt32(1)
                                    .FullAtom("url ", 0, 1, _ => { }))) // data is in the same file
                            .Atom("stbl", stbl => WriteSampleTable(stbl, unit))))));

            return builder.ToArray();
        }

        private static byte TimeVersion(ulong duration) => (byte)(duration > uint.MaxValue ? 1 : 0);

        private AtomBuilder WriteTimes(AtomBuilder x, ulong duration)
        {
            // Creation and modification time are not set
            return TimeVersion(duration) == 1
                ? x.Zeros(16).UInt32(FpsNumerator).UInt64(duration)
                : x.Zeros(8).UInt32(FpsNumerator).UInt32((uint)duration);
        }

        private static AtomBuilder WriteTrackTimes(AtomBuilder x, ulong duration)
        {
            return TimeVersion(duration) == 1
                ? x.Zeros(16).UInt32(TrackId).Zeros(4).UInt64(duration)
                : x.Zeros(8).UInt32(TrackId).Zeros(4).UInt32((uint)duration);
        }

        private static byte[] IdentityMatrix { get; } = new AtomBuilder()
            .UInt32(0x00010000).Zeros(12)
            .UInt32(0x00010000).Zeros(12)
            .UInt32(0x40000000)
            .ToArray();

        private void WriteSampleTable(AtomBuilder stbl, TemporalUnit unit)
        {
            stbl.FullAtom("stsd", 0, 0, x => x
                .UInt32(1)
                .Atom("av01", entry => WriteSampleEntry(entry, unit)));

            var durations = GetSampleDurations();
            stbl.FullAtom("stts", 0, 0, x =>
            {
                x.UInt32((uint)durations.Count);
                foreach (var (count, duration) in durations) x.UInt32(count).UInt32(duration);
            });

            stbl.FullAtom("stss", 0, 0, x =>
            {
                x.UInt32((uint)keyFrames.Count);
                foreach (var number in keyFrames) x.UInt32(number);
            });

            stbl.FullAtom("stsc", 0, 0, WriteSampleToChunk);

            stbl.FullAtom("stsz", 0, 0, x =>
            {
                x.UInt32(0).UInt32((uint)samples.Count);
                foreach (var sample in samples) x.UInt32(sample.Size);
            });

            // 32 bit offsets are sufficient for files up to 4 GB
            if (chunkOffsets[^1] <= uint.MaxValue)
            {
                stbl.FullAtom("stco", 0, 0, x =>
                {
                    x.UInt32((uint)chunkOffsets.Count);
                    foreach (var offset in chunkOffsets) x.UInt32((uint)offset);
                });
            }
            else
            {
                stbl.FullAtom("co64", 0, 0, x =>
                {
                    x.UInt32((uint)chunkOffsets.Count);
                    foreach (var offset in chunkOffsets) x.UInt64(offset);
                });
            }
        }

        private void WriteSampleEntry(AtomBuilder entry, TemporalUnit unit)
        {
            entry
                .Zeros(6)
                .UInt16(1) // data reference index
                .Zeros(16)
                .UInt16(Width)
                .UInt16(Height)
                .UInt32(0x00480000) // 72 dpi
                .UInt32(0x00480000)
                .UInt32(0)
                .UInt16(1) // frames per sample
                .Zeros(32) // compressor name
                .UInt16(24) // depth
                .UInt16(0xFFFF) // no color table
                .Atom("av1C", x => x.Bytes(unit.CreateCodecConfiguration()));
        }

        // The duration of a frame reaches to the next one, equal durations are grouped
        private List<(uint Count, uint Duration)> GetSampleDurations()
        {
            var result = new List<(uint Count, uint Duration)>();
            for (int i = 0; i < samples.Count; i++)
            {
                var next = i + 1 < samples.Count ? samples[i + 1].Timestamp : samples[i].Timestamp + 1;
                var duration = checked((uint)((next - samples[i].Timestamp) * FpsDenominator));

                if (result.Count > 0 && result[^1].Duration == duration)
                {
                    result[^1] = (result[^1].Count + 1, duration);
                }
                else
                {
                    result.Add((1, duration));
                }
            }
            return result;
        }

        private void WriteSampleToChunk(AtomBuilder x)
        {
            var fullChunks = samples.Count / samplesPerChunk;
            var remaining = samples.Count % samplesPerChunk;

            x.UInt32((fullChunks > 0 ? 1u : 0u) + (remaining > 0 ? 1u : 0u));
            if (fullChunks > 0) x.UInt32(1).UInt32((uint)samplesPerChunk).UInt32(1);
            if (remaining > 0) x.UInt32((uint)fullChunks + 1).UInt32((uint)remaining).UInt32(1);
        }
    }
}
