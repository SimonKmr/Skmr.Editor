namespace Skmr.Editor.Engine.Bitstreams.AV1
{
    /// <summary>
    /// All OBUs that belong to one displayed frame, as returned by the encoder in one packet.
    /// </summary>
    public class TemporalUnit
    {
        private const int ObuSequenceHeader = 1;
        private const int ObuTemporalDelimiter = 2;
        private const int ObuFrameHeader = 3;
        private const int ObuFrame = 6;

        /// <summary>
        /// The OBUs without temporal delimiters, as they are stored in MP4 and Matroska.
        /// </summary>
        public byte[] Data { get; }

        /// <summary>
        /// True if decoding can start here: a shown key frame together with its sequence header.
        /// </summary>
        public bool IsKeyFrame { get; }

        /// <summary>
        /// The complete sequence header OBU including its size, or null if there is none.
        /// </summary>
        public byte[]? SequenceHeaderObu { get; }

        public SequenceHeader? SequenceHeader { get; }

        public TemporalUnit(ReadOnlySpan<byte> data)
        {
            using var output = new MemoryStream(data.Length);
            bool? startsWithKeyFrame = null;

            while (!data.IsEmpty)
            {
                var type = (data[0] >> 3) & 0b1111;
                var headerSize = (data[0] & 0b100) != 0 ? 2 : 1;
                var hasSize = (data[0] & 0b10) != 0;

                if (data.Length < headerSize)
                {
                    throw new InvalidDataException("Unexpected end of AV1 data");
                }

                var payload = data[headerSize..];
                var sizeLength = 0;
                if (hasSize)
                {
                    var size = ReadLeb128(payload, out sizeLength);
                    if (size > (ulong)(payload.Length - sizeLength))
                    {
                        throw new InvalidDataException("AV1 OBU is larger than the available data");
                    }
                    payload = payload.Slice(sizeLength, (int)size);
                }

                var obu = data[..(headerSize + sizeLength + payload.Length)];
                data = data[obu.Length..];

                if (type == ObuTemporalDelimiter) continue;
                output.Write(obu);

                if (type == ObuSequenceHeader && SequenceHeaderObu is null)
                {
                    SequenceHeader = new SequenceHeader(payload);
                    SequenceHeaderObu = CreateObu(obu[..headerSize], payload);
                }
                else if (type is ObuFrame or ObuFrameHeader && startsWithKeyFrame is null)
                {
                    // show_existing_frame = 0, frame_type = 0 (KEY_FRAME), show_frame = 1
                    startsWithKeyFrame = payload.Length > 0 && payload[0] >> 4 == 0b0001;
                }
            }

            Data = output.ToArray();
            IsKeyFrame = startsWithKeyFrame == true && SequenceHeader is not null;
        }

        /// <summary>
        /// AV1CodecConfigurationRecord, used by MP4 (av1C) and Matroska (CodecPrivate).
        /// </summary>
        public byte[] CreateCodecConfiguration()
        {
            if (SequenceHeader is null || SequenceHeaderObu is null)
            {
                throw new InvalidOperationException("The codec configuration requires a sequence header");
            }

            var header = SequenceHeader;
            var result = new byte[4 + SequenceHeaderObu.Length];
            result[0] = 0x81; // marker and version
            result[1] = (byte)(header.Profile << 5 | header.Level);
            result[2] = (byte)(
                Bit(header.HighTier, 7) |
                Bit(header.HighBitdepth, 6) |
                Bit(header.TwelveBit, 5) |
                Bit(header.Monochrome, 4) |
                Bit(header.SubsamplingX, 3) |
                Bit(header.SubsamplingY, 2) |
                header.ChromaSamplePosition);
            result[3] = 0; // no initial presentation delay
            SequenceHeaderObu.CopyTo(result, 4);
            return result;
        }

        private static int Bit(bool value, int position) => value ? 1 << position : 0;

        private static byte[] CreateObu(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload)
        {
            using var stream = new MemoryStream();
            stream.WriteByte((byte)(header[0] | 0b10)); // obu_has_size_field
            stream.Write(header[1..]);

            var size = payload.Length;
            while (size >= 0x80)
            {
                stream.WriteByte((byte)(size | 0x80));
                size >>= 7;
            }
            stream.WriteByte((byte)size);

            stream.Write(payload);
            return stream.ToArray();
        }

        private static ulong ReadLeb128(ReadOnlySpan<byte> data, out int length)
        {
            ulong result = 0;
            for (length = 0; length < 8 && length < data.Length;)
            {
                var value = data[length];
                result |= (ulong)(value & 0x7F) << (7 * length);
                length++;
                if ((value & 0x80) == 0) return result;
            }
            throw new InvalidDataException("Invalid size of an AV1 OBU");
        }
    }
}
