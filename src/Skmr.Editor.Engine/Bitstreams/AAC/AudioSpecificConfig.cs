namespace Skmr.Editor.Engine.Bitstreams.AAC
{
    /// <summary>
    /// Describes an AAC stream. Containers store it next to the frames, for example as
    /// CodecPrivate in Matroska.
    /// </summary>
    public class AudioSpecificConfig
    {
        public const int LowComplexity = 2;
        private const int SpectralBandReplication = 5;
        private const int ParametricStereo = 29;
        private const int EscapeObjectType = 31;
        private const int EscapeSampleRate = 15;

        private static readonly int[] sampleRates =
            [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

        // Other sample rates use the tables of the closest standard rate
        private static readonly int[] sampleRateLimits =
            [92017, 75132, 55426, 46009, 37566, 27713, 23004, 18783, 13856, 11502, 9391, 0];

        /// <summary>2 is AAC-LC</summary>
        public int ObjectType { get; }

        /// <summary>Sample rate of the AAC-LC part. HE-AAC doubles it with an extension.</summary>
        public int SampleRate { get; }

        /// <summary>1 to 6 are the number of channels, 7 stands for 7.1, 0 for a custom layout</summary>
        public int ChannelConfiguration { get; }

        public int Channels => ChannelConfiguration == 7 ? 8 : ChannelConfiguration;

        /// <summary>What decoders with all extensions of HE-AAC return</summary>
        public int OutputSampleRate { get; }
        public int OutputChannels { get; }

        /// <summary>1024 samples per channel, or 960 for some broadcast streams</summary>
        public int FrameSize { get; } = 1024;

        /// <summary>Index for the tables that depend on the sample rate</summary>
        internal int SampleRateIndex => Array.FindIndex(sampleRateLimits, x => SampleRate >= x);

        public AudioSpecificConfig(int sampleRate, int channelConfiguration, int objectType = LowComplexity)
        {
            if (!sampleRates.Contains(sampleRate))
            {
                throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Not a standard AAC sample rate");
            }
            ArgumentOutOfRangeException.ThrowIfNegative(channelConfiguration);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(channelConfiguration, 7);
            ArgumentOutOfRangeException.ThrowIfLessThan(objectType, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(objectType, 4);

            SampleRate = sampleRate;
            ChannelConfiguration = channelConfiguration;
            ObjectType = objectType;
            (OutputSampleRate, OutputChannels) = (SampleRate, Channels);
        }

        public AudioSpecificConfig(ReadOnlySpan<byte> data)
        {
            var reader = new BitReader(data);

            ObjectType = ReadObjectType(ref reader);
            SampleRate = ReadSampleRate(ref reader);
            ChannelConfiguration = (int)reader.ReadBits(4);

            (OutputSampleRate, OutputChannels) = (SampleRate, Channels);

            if (ObjectType is SpectralBandReplication or ParametricStereo)
            {
                OutputSampleRate = ReadSampleRate(ref reader);
                if (ObjectType == ParametricStereo && Channels == 1) OutputChannels = 2;
                ObjectType = ReadObjectType(ref reader);
            }

            if (ChannelConfiguration > 7) throw new InvalidDataException("Invalid AAC channel configuration");
            if (reader.ReadFlag()) FrameSize = 960;
        }

        public byte[] ToArray()
        {
            var writer = new BitWriter();
            writer.Write((uint)ObjectType, 5);
            writer.Write((uint)HeaderSampleRateIndex, 4);
            if (HeaderSampleRateIndex == EscapeSampleRate) writer.Write((uint)SampleRate, 24);
            writer.Write((uint)ChannelConfiguration, 4);
            writer.Write(FrameSize == 960);
            writer.Write(0, 2); // no core coder, no extension
            return writer.ToArray();
        }

        internal int HeaderSampleRateIndex
        {
            get
            {
                var index = Array.IndexOf(sampleRates, SampleRate);
                return index < 0 ? EscapeSampleRate : index;
            }
        }

        internal static int GetSampleRate(int index)
        {
            return index < sampleRates.Length
                ? sampleRates[index]
                : throw new InvalidDataException("Invalid AAC sample rate");
        }

        private static int ReadObjectType(ref BitReader reader)
        {
            var type = (int)reader.ReadBits(5);
            return type == EscapeObjectType ? 32 + (int)reader.ReadBits(6) : type;
        }

        private static int ReadSampleRate(ref BitReader reader)
        {
            var index = (int)reader.ReadBits(4);
            return index == EscapeSampleRate ? (int)reader.ReadBits(24) : GetSampleRate(index);
        }
    }
}
