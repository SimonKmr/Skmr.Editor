namespace Skmr.Editor.Engine.Bitstreams.AAC
{
    /// <summary>
    /// Reads the frames of an .aac file with ADTS headers.
    /// </summary>
    public class Reader : IDisposable
    {
        private readonly Stream stream;
        private byte[]? firstFrame;

        public AudioSpecificConfig Config { get; private set; }

        public Reader(Stream stream)
        {
            this.stream = stream;

            // The first header describes the whole stream
            firstFrame = ReadFrame(out var config) ?? throw new InvalidDataException("The AAC stream is empty");
            Config = config!;
        }

        /// <param name="frame">Without the ADTS header</param>
        /// <returns>False at the end of the stream</returns>
        public bool Read(out byte[]? frame)
        {
            frame = firstFrame ?? ReadFrame(out _);
            firstFrame = null;
            return frame is not null;
        }

        private byte[]? ReadFrame(out AudioSpecificConfig? config)
        {
            config = null;

            var header = new byte[Writer.HeaderSize];
            var count = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (count == 0) return null;
            if (count < header.Length) throw new EndOfStreamException("Unexpected end of the AAC stream");

            var reader = new BitReader(header);
            if (reader.ReadBits(12) != 0xFFF) throw new InvalidDataException("Expected an ADTS header");
            reader.Skip(3);
            var hasChecksum = !reader.ReadFlag();
            var objectType = (int)reader.ReadBits(2) + 1;
            var sampleRate = AudioSpecificConfig.GetSampleRate((int)reader.ReadBits(4));
            reader.Skip(1);
            var channels = (int)reader.ReadBits(3);
            reader.Skip(4);
            var length = (int)reader.ReadBits(13) - header.Length;
            reader.Skip(11);
            if (reader.ReadBits(2) != 0) throw new NotSupportedException("Several AAC frames per ADTS header");

            if (hasChecksum)
            {
                stream.ReadExactly(new byte[2]);
                length -= 2;
            }
            if (length < 0) throw new InvalidDataException("Invalid length of an ADTS frame");

            config = new AudioSpecificConfig(sampleRate, channels, objectType);
            var frame = new byte[length];
            stream.ReadExactly(frame);
            return frame;
        }

        public void Dispose()
        {
            stream.Dispose();
        }
    }
}
