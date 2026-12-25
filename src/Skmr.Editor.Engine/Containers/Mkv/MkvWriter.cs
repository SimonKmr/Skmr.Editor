using Skmr.Editor.Engine.Containers.Formats;
using System.Buffers.Binary;

namespace Skmr.Editor.Engine.Containers.Mkv
{
    /// <summary>
    /// Writes a video and an optional audio track to a Matroska file.
    /// Without any video frames the file stays empty.
    /// </summary>
    public class MkvWriter : MediaContainerWriter
    {
        //https://www.matroska.org/technical/elements.html
        //https://www.matroska.org/technical/codec_specs.html
        private const int VideoTrack = 1;
        private const int AudioTrack = 2;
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

        /// <param name="video">Codec of the video frames, AV1 by default</param>
        /// <param name="audio">Codec of the audio frames, null for videos without audio</param>
        public MkvWriter(
            Stream stream, int width, int height, int fpsNumerator, int fpsDenominator = 1,
            IVideoFormat? video = null, IAudioFormat? audio = null)
            : base(stream, width, height, fpsNumerator, fpsDenominator, video, audio)
        {
            start = stream.Position;
        }

        protected override void WriteStart()
        {
            WriteFileStart(segmentSize: null, cuesPosition: 0);
        }

        protected override void WritePacket(Packet packet)
        {
            var time = packet.IsVideo ? ToTicks(packet.Time) : ToAudioTicks(packet.Time);
            var isCue = packet.IsVideo && packet.IsKeyFrame;

            if (cluster is null || isCue || time - clusterTime > MaxClusterDuration)
            {
                WriteCluster();

                cluster = new EbmlBuilder().UInt(ElementId.Timestamp, (ulong)time);
                clusterTime = time;

                if (isCue)
                {
                    cues.Add(new Cue(time, Stream.Position - segmentDataStart));
                }
            }

            var block = new byte[4 + packet.Data.Length];
            block[0] = (byte)(0x80 | (packet.IsVideo ? VideoTrack : AudioTrack));
            BinaryPrimitives.WriteInt16BigEndian(block.AsSpan(1), (short)(time - clusterTime));
            block[3] = (byte)(packet.IsKeyFrame ? 0x80 : 0);
            packet.Data.CopyTo(block, 4);
            cluster.Binary(ElementId.SimpleBlock, block);
        }

        protected override void WriteEnd()
        {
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

        // The delay stays included, players subtract CodecDelay
        private long ToAudioTicks(long samples)
        {
            return (samples * TicksPerSecond + Audio!.SampleRate / 2) / Audio.SampleRate;
        }

        private ulong ToNanoseconds(int samples) => (ulong)samples * 1_000_000_000 / (ulong)Audio!.SampleRate;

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
            var duration = ToTicks(LastTimestamp + 1);
            if (Audio is not null)
            {
                duration = Math.Max(duration, ToAudioTicks(Math.Max(0, AudioLength - Audio.Delay)));
            }

            return new EbmlBuilder().Master(ElementId.Info, x => x
                .UInt(ElementId.TimestampScale, NanosecondsPerTick)
                .Text(ElementId.MuxingApp, "Skmr.Editor")
                .Text(ElementId.WritingApp, "Skmr.Editor")
                .Float(ElementId.Duration, duration)).ToArray();
        }

        private byte[] CreateTracks()
        {
            var frameDuration = 1_000_000_000UL * FpsDenominator / FpsNumerator;

            return new EbmlBuilder().Master(ElementId.Tracks, tracks =>
            {
                tracks.Master(ElementId.TrackEntry, x =>
                {
                    WriteTrackStart(x, VideoTrack, MkvTrackType.Video);
                    // Otherwise it is only the unit of the times, and the length of the frames is different
                    if (FpsNumerator / FpsDenominator < TicksPerSecond) x.UInt(ElementId.DefaultDuration, Math.Max(1, frameDuration));
                    x.Text(ElementId.CodecId, Video.MatroskaCodecId);
                    var configuration = Video.CreateMatroskaConfiguration();
                    if (configuration.Length > 0) x.Binary(ElementId.CodecPrivate, configuration);
                    x.Master(ElementId.Video, video =>
                    {
                        video.UInt(ElementId.PixelWidth, Width).UInt(ElementId.PixelHeight, Height);
                        if (Video.Color == new VideoColor()) return;
                        video.Master(ElementId.Colour, color => color
                            .UInt(ElementId.MatrixCoefficients, (ulong)Video.Color.Matrix)
                            .UInt(ElementId.TransferCharacteristics, (ulong)Video.Color.Transfer));
                    });
                });

                if (Audio is null) return;
                tracks.Master(ElementId.TrackEntry, x => WriteTrackStart(x, AudioTrack, MkvTrackType.Audio)
                    .Text(ElementId.CodecId, Audio.MatroskaCodecId)
                    .Binary(ElementId.CodecPrivate, Audio.CreateMatroskaConfiguration())
                    .UInt(ElementId.CodecDelay, ToNanoseconds(Audio.Delay))
                    .UInt(ElementId.SeekPreRoll, ToNanoseconds(Audio.SeekPreRoll))
                    .Master(ElementId.Audio, audio => audio
                        .Float(ElementId.SamplingFrequency, Audio.SampleRate)
                        .UInt(ElementId.Channels, (ulong)Audio.Channels)));
            }).ToArray();
        }

        private static EbmlBuilder WriteTrackStart(EbmlBuilder entry, int number, MkvTrackType type)
        {
            return entry
                .UInt(ElementId.TrackNumber, (ulong)number)
                .UInt(ElementId.TrackUid, (ulong)number)
                .UInt(ElementId.TrackType, (ulong)type)
                .UInt(ElementId.FlagLacing, 0)
                .Text(ElementId.Language, "und");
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
                            .UInt(ElementId.CueTrack, VideoTrack)
                            .UInt(ElementId.CueClusterPosition, (ulong)cue.ClusterPosition)));
                }
            }).ToArray();
        }
    }
}
