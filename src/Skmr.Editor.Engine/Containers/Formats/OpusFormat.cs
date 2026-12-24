using Skmr.Editor.Engine.Containers.Mp4;
using System.Buffers.Binary;

namespace Skmr.Editor.Engine.Containers.Formats
{
    public class OpusFormat : IAudioFormat
    {
        //RFC 6716, RFC 7845
        //https://opus-codec.org/docs/opus_in_isobmff.html
        private const int HeaderSize = 19;

        private readonly byte[] header;

        public string Mp4SampleEntry => "Opus";
        public string MatroskaCodecId => "A_OPUS";

        // Opus always uses 48 kHz for its timestamps
        public int SampleRate => 48000;
        public int Channels => header[9];
        public int Delay => BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(10));
        public int SeekPreRoll => 3840; // 80 ms

        /// <param name="header">"OpusHead" structure, for example the CodecPrivate of a Matroska track</param>
        public OpusFormat(byte[] header)
        {
            if (header.Length < HeaderSize || !header.AsSpan().StartsWith("OpusHead"u8))
            {
                throw new ArgumentException("Not an OpusHead structure", nameof(header));
            }
            this.header = header;
        }

        public int GetDuration(ReadOnlySpan<byte> frame)
        {
            // The first byte contains the configuration and the number of frames in the packet
            var configuration = frame[0] >> 3;
            var size = configuration switch
            {
                < 12 => (configuration % 4) switch { 0 => 480, 1 => 960, 2 => 1920, _ => 2880 },
                < 16 => configuration % 2 == 0 ? 480 : 960,
                _ => 120 << (configuration % 4),
            };

            var count = (frame[0] & 0b11) switch
            {
                0 => 1,
                1 or 2 => 2,
                _ => frame.Length > 1 ? frame[1] & 0b111111 : throw new InvalidDataException("Invalid Opus packet"),
            };
            return size * count;
        }

        public byte[] CreateMatroskaConfiguration() => header;

        public byte[] CreateMp4Configuration()
        {
            // Same content as OpusHead, but with a different byte order
            return new AtomBuilder().Atom("dOps", x => x
                .Byte(0) // version
                .Byte(Channels)
                .UInt16((ushort)Delay)
                .UInt32(BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12)))
                .UInt16(BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(16)))
                .Bytes(header.AsSpan(18)))
                .ToArray();
        }
    }
}
