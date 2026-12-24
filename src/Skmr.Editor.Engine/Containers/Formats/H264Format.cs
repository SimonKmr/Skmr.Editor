using Skmr.Editor.Engine.Bitstreams.H264;
using Skmr.Editor.Engine.Containers.Mp4;

namespace Skmr.Editor.Engine.Containers.Formats
{
    /// <summary>
    /// H.264 from an encoder (with start codes) or from another container (with lengths).
    /// </summary>
    public class H264Format : IVideoFormat
    {
        //ISO/IEC 14496-15
        private readonly bool hasLengths;
        private readonly int lengthSize = 4;
        private byte[]? configuration;

        public string Mp4SampleEntry => "avc1";
        public string Mp4Brand => "avc1";
        public string MatroskaCodecId => "V_MPEG4/ISO/AVC";
        public bool CanReorderFrames => true;

        /// <summary>For frames with start codes (Annex B), as returned by encoders</summary>
        public H264Format()
        {
        }

        /// <summary>For frames from MP4 or Matroska, where the length replaces the start codes</summary>
        /// <param name="configuration">avcC or CodecPrivate of the source</param>
        public H264Format(byte[] configuration)
        {
            if (configuration.Length < 7 || configuration[0] != 1)
            {
                throw new ArgumentException("Not an AVCDecoderConfigurationRecord", nameof(configuration));
            }

            this.configuration = configuration;
            hasLengths = true;
            lengthSize = (configuration[4] & 0b11) + 1;
        }

        public VideoSample Read(ReadOnlySpan<byte> frame)
        {
            var units = hasLengths ? NalUnit.SplitByLength(frame, lengthSize) : NalUnit.SplitByStartCode(frame);
            if (!units.Any(x => x.IsPicture)) throw new InvalidDataException("The H.264 frame does not contain a picture");

            var isKeyFrame = units.Any(x => x.Type == NalUnit.InstantRefresh);
            if (hasLengths) return new VideoSample(frame.ToArray(), isKeyFrame);

            UpdateConfiguration(units);

            var data = new MemoryStream(frame.Length + 16);
            foreach (var unit in units)
            {
                // The parameter sets are part of the configuration, delimiters are not allowed
                if (unit.Type is NalUnit.SequenceParameters or NalUnit.PictureParameters or NalUnit.Delimiter) continue;

                data.Write([(byte)(unit.Data.Length >> 24), (byte)(unit.Data.Length >> 16), (byte)(unit.Data.Length >> 8), (byte)unit.Data.Length]);
                data.Write(unit.Data);
            }
            return new VideoSample(data.ToArray(), isKeyFrame);
        }

        public byte[] CreateMp4Configuration()
        {
            return new AtomBuilder().Atom("avcC", x => x.Bytes(CreateMatroskaConfiguration())).ToArray();
        }

        public byte[] CreateMatroskaConfiguration()
        {
            return configuration ?? throw new InvalidOperationException("The configuration requires a key frame");
        }

        private void UpdateConfiguration(IReadOnlyList<NalUnit> units)
        {
            var sequence = units.Where(x => x.Type == NalUnit.SequenceParameters).Select(x => x.Data).ToList();
            var picture = units.Where(x => x.Type == NalUnit.PictureParameters).Select(x => x.Data).ToList();
            if (sequence.Count == 0 && picture.Count == 0) return;

            if (configuration is null && (sequence.Count == 0 || picture.Count == 0))
            {
                throw new InvalidDataException("The first H.264 frame needs both sequence and picture parameters");
            }

            // Encoders usually repeat the same parameters before every key frame
            if (configuration is not null)
            {
                if (sequence.Concat(picture).All(x => configuration.AsSpan().IndexOf(x) >= 0)) return;
                throw new NotSupportedException("The H.264 parameters changed within the video");
            }

            configuration = CreateConfiguration(sequence, picture);
        }

        private static byte[] CreateConfiguration(List<byte[]> sequence, List<byte[]> picture)
        {
            var parameters = new SequenceParameters(sequence[0]);
            var builder = new AtomBuilder()
                .Byte(1)
                .Byte(parameters.Profile)
                .Byte(parameters.Compatibility)
                .Byte(parameters.Level)
                .Byte(0b11111100 | 3) // lengths with four bytes
                .Byte(0b11100000 | sequence.Count);
            foreach (var x in sequence) builder.UInt16((ushort)x.Length).Bytes(x);

            builder.Byte(picture.Count);
            foreach (var x in picture) builder.UInt16((ushort)x.Length).Bytes(x);

            if (parameters.HasChromaFormat)
            {
                builder
                    .Byte(0b11111100 | parameters.ChromaFormat)
                    .Byte(0b11111000 | (parameters.LumaBitDepth - 8))
                    .Byte(0b11111000 | (parameters.ChromaBitDepth - 8))
                    .Byte(0); // no extensions
            }
            return builder.ToArray();
        }
    }
}
