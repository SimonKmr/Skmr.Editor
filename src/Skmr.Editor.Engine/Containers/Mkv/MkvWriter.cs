using Skmr.Editor.Engine.Bitstreams.AV1;
using System.Buffers.Binary;

namespace Skmr.Editor.Engine.Containers.Mkv
{
    /// <summary>
    /// Writes a single AV1 video track to a Matroska file. Without any frames the file stays empty.
    /// </summary>
    public class MkvWriter : VideoContainerWriter
    {
        //https://www.matroska.org/technical/elements.html
        //https://github.com/ietf-wg-cellar/matroska-specification/blob/master/codec/av1.md
        private const int TrackNumber = 1;
        private const uint NanosecondsPerTick = 1_000_000;
        private const int TicksPerSecond = 1000;
        private const int MaxClusterDuration = 5 * TicksPerSecond;
        private const ulong UnknownSize = 0x01FFFFFFFFFFFFFF;

        private readonly record struct Cue(long Time, long ClusterPosition);

        private readonly List<Cue> cues = new();
        private readonly long start;
        private long segmentDataStart;
        private EbmlBuilder? cluster;
        private long clusterTime;
        private byte[]? codecPrivate;

        public MkvWriter(Stream stream, int width, int height, int fpsNumerator, int fpsDenominator = 1)
            : base(stream, width, height, fpsNumerator, fpsDenominator)
        {
            start = stream.Position;
        }

        protected override void AppendFrame(long timestamp, ReadOnlySpan<byte> data)
        {
            var unit = new TemporalUnit(data);

            if (codecPrivate is null)
            {
                if (!unit.IsKeyFrame)
                {
                    throw new InvalidDataException("The first frame has to be an AV1 key frame");
                }

                codecPrivate = unit.CreateCodecConfiguration();
                WriteFileStart(segmentSize: null, cuesPosition: 0);
            }

            var time = ToTicks(timestamp);
            if (cluster is null || unit.IsKeyFrame || time - clusterTime > MaxClusterDuration)
            {
                WriteCluster();

                cluster = new EbmlBuilder().UInt(ElementId.Timestamp, (ulong)time);
                clusterTime = time;

                if (unit.IsKeyFrame)
                {
                    cues.Add(new Cue(time, Stream.Position - segmentDataStart));
                }
            }

            var block = new byte[4 + unit.Data.Length];
            block[0] = 0x80 | TrackNumber;
            BinaryPrimitives.WriteInt16BigEndian(block.AsSpan(1), (short)(time - clusterTime));
            block[3] = (byte)(unit.IsKeyFrame ? 0x80 : 0);
            unit.Data.CopyTo(block, 4);
            cluster.Binary(ElementId.SimpleBlock, block);
        }

        protected override void Complete()
        {
            if (codecPrivate is null) return;

            WriteCluster();

            var cuesPosition = Stream.Position - segmentDataStart;
            Stream.Write(CreateCues());

            // Has the same length as at the beginning, only sizes and positions change
            var end = Stream.Position;
            Stream.Position = start;
            WriteFileStart(end - segmentDataStart, cuesPosition);
            Stream.Position = end;
        }

        private long ToTicks(long timestamp)
        {
            return (timestamp * TicksPerSecond * FpsDenominator + FpsNumerator / 2) / FpsNumerator;
        }

        private void WriteCluster()
        {
            if (cluster is null) return;

            Stream.Write(new EbmlBuilder().Binary(ElementId.Cluster, cluster.ToArray()).ToArray());
            cluster = null;
        }

        private void WriteFileStart(long? segmentSize, long cuesPosition)
        {
            var header = new EbmlBuilder()
                .Master(ElementId.Ebml, x => x
                    .UInt(ElementId.EbmlVersion, 1)
                    .UInt(ElementId.EbmlReadVersion, 1)
                    .UInt(ElementId.EbmlMaxIdLength, 4)
                    .UInt(ElementId.EbmlMaxSizeLength, 8)
                    .Text(ElementId.DocType, "matroska")
                    .UInt(ElementId.DocTypeVersion, 4)
                    .UInt(ElementId.DocTypeReadVersion, 2))
                .Id(ElementId.Segment);
            Stream.Write(header.ToArray());

            Span<byte> size = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(size, segmentSize is null ? UnknownSize : 1UL << 56 | (ulong)segmentSize);
            Stream.Write(size);
            segmentDataStart = Stream.Position;

            var info = CreateInfo();
            var tracks = CreateTracks();

            // The size of the seek head does not depend on the positions
            var infoPosition = CreateSeekHead(0, 0, 0).Length;
            var tracksPosition = infoPosition + info.Length;

            Stream.Write(CreateSeekHead(infoPosition, tracksPosition, cuesPosition));
            Stream.Write(info);
            Stream.Write(tracks);
        }

        private static byte[] CreateSeekHead(long info, long tracks, long cues)
        {
            return new EbmlBuilder().Master(ElementId.SeekHead, x =>
            {
                AddSeek(x, ElementId.Info, info);
                AddSeek(x, ElementId.Tracks, tracks);
                AddSeek(x, ElementId.Cues, cues);
            }).ToArray();
        }

        private static void AddSeek(EbmlBuilder seekHead, ElementId id, long position)
        {
            seekHead.Master(ElementId.Seek, x => x
                .Binary(ElementId.SeekId, EbmlBuilder.GetIdBytes(id))
                .FixedUInt(ElementId.SeekPosition, (ulong)position));
        }

        private byte[] CreateInfo()
        {
            return new EbmlBuilder().Master(ElementId.Info, x => x
                .UInt(ElementId.TimestampScale, NanosecondsPerTick)
                .Text(ElementId.MuxingApp, "Skmr.Editor")
                .Text(ElementId.WritingApp, "Skmr.Editor")
                .Float(ElementId.Duration, ToTicks(LastTimestamp + 1))).ToArray();
        }

        private byte[] CreateTracks()
        {
            var frameDuration = 1_000_000_000UL * FpsDenominator / FpsNumerator;

            return new EbmlBuilder().Master(ElementId.Tracks, tracks => tracks
                .Master(ElementId.TrackEntry, x => x
                    .UInt(ElementId.TrackNumber, TrackNumber)
                    .UInt(ElementId.TrackUid, TrackNumber)
                    .UInt(ElementId.TrackType, (ulong)MkvTrackType.Video)
                    .UInt(ElementId.FlagLacing, 0)
                    .UInt(ElementId.DefaultDuration, Math.Max(1, frameDuration))
                    .Text(ElementId.Language, "und")
                    .Text(ElementId.CodecId, "V_AV1")
                    .Binary(ElementId.CodecPrivate, codecPrivate)
                    .Master(ElementId.Video, video => video
                        .UInt(ElementId.PixelWidth, Width)
                        .UInt(ElementId.PixelHeight, Height)))).ToArray();
        }

        private byte[] CreateCues()
        {
            return new EbmlBuilder().Master(ElementId.Cues, x =>
            {
                foreach (var cue in cues)
                {
                    x.Master(ElementId.CuePoint, point => point
                        .UInt(ElementId.CueTime, (ulong)cue.Time)
                        .Master(ElementId.CueTrackPositions, positions => positions
                            .UInt(ElementId.CueTrack, TrackNumber)
                            .UInt(ElementId.CueClusterPosition, (ulong)cue.ClusterPosition)));
                }
            }).ToArray();
        }
    }
}
