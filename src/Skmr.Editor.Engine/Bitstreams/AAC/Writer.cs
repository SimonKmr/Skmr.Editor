namespace Skmr.Editor.Engine.Bitstreams.AAC
{
    /// <summary>
    /// Writes AAC frames to an .aac file. Each frame gets an ADTS header, so that players can open it directly.
    /// </summary>
    public class Writer : IDisposable
    {
        internal const int HeaderSize = 7;
        private const int MaxFrameLength = (1 << 13) - 1;
        private const int VariableBitrate = 0x7FF;

        private readonly Stream stream;
        private readonly AudioSpecificConfig config;

        public Writer(Stream stream, AudioSpecificConfig config)
        {
            if (config.ChannelConfiguration == 0 || config.FrameSize != 1024 || config.ObjectType > 4
                || config.HeaderSampleRateIndex > 12)
            {
                throw new NotSupportedException("The configuration can not be stored in ADTS");
            }

            this.stream = stream;
            this.config = config;
        }

        public void Write(byte[] frame)
        {
            var length = frame.Length + HeaderSize;
            if (length > MaxFrameLength) throw new ArgumentException("The frame is too large for ADTS", nameof(frame));

            var header = new BitWriter();
            header.Write(0xFFF, 12); // sync word
            header.Write(0, 1 + 2); // MPEG-4, layer
            header.Write(1, 1); // no checksum
            header.Write((uint)config.ObjectType - 1, 2);
            header.Write((uint)config.HeaderSampleRateIndex, 4);
            header.Write(0, 1);
            header.Write((uint)config.ChannelConfiguration, 3);
            header.Write(0, 4);
            header.Write((uint)length, 13);
            header.Write(VariableBitrate, 11);
            header.Write(0, 2); // one frame per header

            stream.Write(header.ToArray());
            stream.Write(frame);
        }

        public void Dispose()
        {
            stream.Dispose();
        }
    }
}
