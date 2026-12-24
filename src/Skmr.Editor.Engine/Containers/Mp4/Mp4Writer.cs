using Skmr.Editor.Engine.Bitstreams.AAC;
using System.Buffers.Binary;

namespace Skmr.Editor.Engine.Containers.Mp4
{
    /// <summary>
    /// Writes an AV1 video track and an optional AAC track to an MP4 file.
    /// Without any video frames the file stays empty.
    /// </summary>
    public class Mp4Writer : MediaContainerWriter
    {
        //https://aomediacodec.github.io/av1-isobmff/
        private const int MediaDataHeaderSize = 16;
        private const uint MovieTimeScale = 1000;

        private readonly long start;
        private readonly Mp4Track video;
        private readonly Mp4Track audio;
        private long mediaDataStart;

        /// <param name="audio">Configuration of the AAC encoder, null for videos without audio</param>
        /// <param name="audioDelay">Delay of the AAC encoder in samples</param>
        public Mp4Writer(
            Stream stream, int width, int height, int fpsNumerator, int fpsDenominator = 1,
            AudioSpecificConfig? audio = null, int audioDelay = 1024)
            : base(stream, width, height, fpsNumerator, fpsDenominator, audio, audioDelay)
        {
            start = stream.Position;

            // One video frame lasts FpsDenominator units
            video = new Mp4Track(1, FpsNumerator);
            this.audio = new Mp4Track(2, (uint)(audio?.SampleRate ?? 1));
        }

        protected override void WriteStart()
        {
            var builder = new AtomBuilder();
            builder.Atom("ftyp", x => x.Text("isom").UInt32(512).Text("isom").Text("iso2").Text("av01").Text("mp41"));
            Stream.Write(builder.ToArray());

            // A size of 1 means that the 64 bit size follows, it is filled in at the end
            mediaDataStart = Stream.Position;
            Stream.Write(new AtomBuilder().UInt32(1).Text("mdat").UInt64(0).ToArray());
        }

        protected override void WritePacket(Packet packet)
        {
            var offset = (ulong)(Stream.Position - start);
            Stream.Write(packet.Data);

            if (packet.IsVideo)
            {
                video.Add(offset, packet.Time * FpsDenominator, packet.Data, packet.IsKeyFrame);
            }
            else
            {
                audio.Add(offset, packet.Time, packet.Data, isKeyFrame: true);
            }
        }

        protected override void WriteEnd()
        {
            var end = Stream.Position;
            Span<byte> size = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(size, end - mediaDataStart);
            Stream.Position = mediaDataStart + MediaDataHeaderSize - size.Length;
            Stream.Write(size);
            Stream.Position = end;

            Stream.Write(CreateMovie());
        }

        private byte[] CreateMovie()
        {
            var videoLength = (LastTimestamp + 1) * FpsDenominator;
            var videoDuration = ToMovieTime(videoLength, video);
            var audioDuration = ToMovieTime(Math.Max(0, AudioLength - AudioDelay), audio);
            var duration = Math.Max(videoDuration, audioDuration);

            var builder = new AtomBuilder();
            builder.Atom("moov", moov =>
            {
                moov.FullAtom("mvhd", TimeVersion(duration), 0, x => WriteTimes(x, MovieTimeScale, duration)
                    .UInt32(0x00010000) // rate 1.0
                    .UInt16(0x0100) // volume 1.0
                    .Zeros(10)
                    .Bytes(IdentityMatrix)
                    .Zeros(24)
                    .UInt32(audio.Id + 1)); // next free track ID

                moov.Atom("trak", trak =>
                {
                    WriteTrackHeader(trak, video, videoDuration, volume: 0, Width, Height);
                    trak.Atom("mdia", mdia =>
                    {
                        WriteMediaHeader(mdia, video, videoLength, "vide", "VideoHandler");
                        mdia.Atom("minf", minf =>
                        {
                            minf.FullAtom("vmhd", 0, 1, x => x.Zeros(8));
                            WriteDataReference(minf);
                            video.WriteSampleTable(minf, videoLength, WriteVideoEntry);
                        });
                    });
                });

                if (audio.IsEmpty) return;
                moov.Atom("trak", trak =>
                {
                    WriteTrackHeader(trak, audio, audioDuration, volume: 0x0100, 0, 0);
                    WriteEditList(trak, audioDuration, AudioDelay);
                    trak.Atom("mdia", mdia =>
                    {
                        WriteMediaHeader(mdia, audio, AudioLength, "soun", "SoundHandler");
                        mdia.Atom("minf", minf =>
                        {
                            minf.FullAtom("smhd", 0, 0, x => x.Zeros(4));
                            WriteDataReference(minf);
                            audio.WriteSampleTable(minf, AudioLength, WriteAudioEntry);
                        });
                    });
                });
            });

            return builder.ToArray();
        }

        // Rounded up, otherwise players could cut off the last frame
        private static ulong ToMovieTime(long time, Mp4Track track)
        {
            return ((ulong)time * MovieTimeScale + track.TimeScale - 1) / track.TimeScale;
        }

        private static byte TimeVersion(ulong duration) => (byte)(duration > uint.MaxValue ? 1 : 0);

        private static AtomBuilder WriteTimes(AtomBuilder x, uint timeScale, ulong duration)
        {
            // Creation and modification time are not set
            return TimeVersion(duration) == 1
                ? x.Zeros(16).UInt32(timeScale).UInt64(duration)
                : x.Zeros(8).UInt32(timeScale).UInt32((uint)duration);
        }

        private static byte[] IdentityMatrix { get; } = new AtomBuilder()
            .UInt32(0x00010000).Zeros(12)
            .UInt32(0x00010000).Zeros(12)
            .UInt32(0x40000000)
            .ToArray();

        private static void WriteTrackHeader(
            AtomBuilder trak, Mp4Track track, ulong duration, ushort volume, ushort width, ushort height)
        {
            var version = TimeVersion(duration);
            trak.FullAtom("tkhd", version, 3, x => // enabled, in movie
            {
                x.Zeros(version == 1 ? 16 : 8).UInt32(track.Id).Zeros(4);
                if (version == 1) x.UInt64(duration);
                else x.UInt32((uint)duration);

                x.Zeros(12)
                    .UInt16(volume)
                    .Zeros(2)
                    .Bytes(IdentityMatrix)
                    .UInt32((uint)width << 16)
                    .UInt32((uint)height << 16);
            });
        }

        // Starts the playback of a track after the given media time
        private static void WriteEditList(AtomBuilder trak, ulong duration, long mediaTime)
        {
            if (mediaTime == 0) return;
            trak.Atom("edts", edts => edts
                .FullAtom("elst", 1, 0, x => x
                    .UInt32(1)
                    .UInt64(duration)
                    .UInt64((ulong)mediaTime)
                    .UInt32(0x00010000))); // rate 1.0
        }

        private static void WriteMediaHeader(AtomBuilder mdia, Mp4Track track, long length, string handler, string name)
        {
            mdia.FullAtom("mdhd", TimeVersion((ulong)length), 0, x => WriteTimes(x, track.TimeScale, (ulong)length)
                .UInt16(0x55C4) // language "und"
                .UInt16(0));
            mdia.FullAtom("hdlr", 0, 0, x => x
                .UInt32(0)
                .Text(handler)
                .Zeros(12)
                .Text(name + "\0"));
        }

        private static void WriteDataReference(AtomBuilder minf)
        {
            minf.Atom("dinf", dinf => dinf
                .FullAtom("dref", 0, 0, x => x
                    .UInt32(1)
                    .FullAtom("url ", 0, 1, _ => { }))); // data is in the same file
        }

        private void WriteVideoEntry(AtomBuilder stsd)
        {
            stsd.Atom("av01", x => x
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
                .Atom("av1C", av1C => av1C.Bytes(VideoConfiguration)));
        }

        private void WriteAudioEntry(AtomBuilder stsd)
        {
            var sampleRate = (uint)Audio!.SampleRate;
            stsd.Atom("mp4a", x => x
                .Zeros(6)
                .UInt16(1) // data reference index
                .Zeros(8)
                .UInt16((ushort)Audio.Channels)
                .UInt16(16) // bits per sample
                .Zeros(4)
                .UInt32(sampleRate <= ushort.MaxValue ? sampleRate << 16 : 0) // higher rates do not fit
                .FullAtom("esds", 0, 0, esds => esds.Bytes(CreateElementaryStreamDescriptor(Audio.ToArray()))));
        }

        // ISO/IEC 14496-1, each descriptor consists of a tag, its size and the content
        private static byte[] CreateElementaryStreamDescriptor(byte[] config)
        {
            const int elementaryStream = 3, decoderConfig = 4, decoderSpecificInfo = 5, syncLayer = 6;

            var specific = new AtomBuilder().Byte(decoderSpecificInfo).Byte(config.Length).Bytes(config).ToArray();
            var decoder = new AtomBuilder()
                .Byte(decoderConfig).Byte(13 + specific.Length)
                .Byte(0x40) // MPEG-4 audio
                .Byte(0x15) // audio stream
                .Zeros(3 + 4 + 4) // buffer size and bitrates are unknown
                .Bytes(specific)
                .ToArray();

            return new AtomBuilder()
                .Byte(elementaryStream).Byte(3 + decoder.Length + 3)
                .Zeros(3)
                .Bytes(decoder)
                .Byte(syncLayer).Byte(1).Byte(2) // predefined for MP4
                .ToArray();
        }
    }
}
