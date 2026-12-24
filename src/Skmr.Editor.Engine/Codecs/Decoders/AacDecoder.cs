using Skmr.Editor.Engine.Bitstreams;
using Skmr.Editor.Engine.Bitstreams.AAC;
using Skmr.Editor.Engine.Codecs.Aac;

namespace Skmr.Editor.Engine.Codecs.Decoders
{
    /// <summary>
    /// Decodes AAC-LC with up to 5.1 channels in the order L, R, C, LFE, Ls, Rs.
    /// HE-AAC is decoded without its extension, which means with half the sample rate.
    /// </summary>
    public class AacDecoder : IAudioDecoder
    {
        //ISO/IEC 14496-3, subpart 4
        private const double SampleScale = 32768;

        private enum Element
        {
            SingleChannel,
            ChannelPair,
            Coupling,
            LowFrequency,
            DataStream,
            ProgramConfig,
            Fill,
            End,
        }

        private class ChannelState
        {
            public double[] Overlap { get; } = new double[FilterBank.FrameSize];
            public double[] Samples { get; } = new double[FilterBank.FrameSize];
            public int WindowShape { get; set; }
        }

        // Output position of each channel in the order of the bitstream, where the center comes first
        private static readonly int[][] channelOrders =
        [
            [], [0], [0, 1], [2, 0, 1], [2, 0, 1, 3], [2, 0, 1, 3, 4], [2, 0, 1, 4, 5, 3],
        ];

        private readonly int sampleRateIndex;
        private readonly int[] channelOrder;
        private readonly ChannelState[] channels;
        private readonly FilterBank filterBank = new();
        private uint randomState = 1;

        public int SampleRate { get; }
        public int Channels => channels.Length;

        /// <param name="config">AudioSpecificConfig, for example the CodecPrivate of a Matroska track</param>
        public AacDecoder(byte[] config) : this(new AudioSpecificConfig(config))
        {
        }

        public AacDecoder(AudioSpecificConfig config)
        {
            if (config.ObjectType != AudioSpecificConfig.LowComplexity)
            {
                throw new NotSupportedException($"Only AAC-LC is supported, not object type {config.ObjectType}");
            }
            if (config.ChannelConfiguration == 0 || config.ChannelConfiguration >= channelOrders.Length)
            {
                throw new NotSupportedException($"Unsupported AAC channel configuration {config.ChannelConfiguration}");
            }
            if (config.FrameSize != FilterBank.FrameSize)
            {
                throw new NotSupportedException($"Unsupported AAC frame size {config.FrameSize}");
            }

            SampleRate = config.SampleRate;
            sampleRateIndex = config.SampleRateIndex;
            channelOrder = channelOrders[config.ChannelConfiguration];
            channels = channelOrder.Select(_ => new ChannelState()).ToArray();
        }

        /// <param name="frame">One frame without ADTS header</param>
        /// <param name="samples">Interleaved samples between -1 and 1</param>
        public bool TryDecode(byte[] frame, out float[]? samples)
        {
            samples = null;
            var streams = ReadStreams(frame);
            if (streams.Count == 0) return false;

            if (streams.Count != Channels)
            {
                throw new InvalidDataException($"The AAC frame has {streams.Count} instead of {Channels} channels");
            }

            samples = new float[Channels * FilterBank.FrameSize];
            for (int i = 0; i < Channels; i++)
            {
                var channel = channels[i];
                var window = streams[i].Window;
                filterBank.Inverse(
                    streams[i].Coefficients, channel.Samples, channel.Overlap,
                    window.Sequence, window.Shape, channel.WindowShape);
                channel.WindowShape = window.Shape;

                for (int j = 0; j < FilterBank.FrameSize; j++)
                {
                    samples[j * Channels + channelOrder[i]] = (float)(channel.Samples[j] / SampleScale);
                }
            }
            return true;
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }

        private List<ChannelStream> ReadStreams(byte[] frame)
        {
            var reader = new BitReader(frame);
            var result = new List<ChannelStream>();

            while (true)
            {
                var element = (Element)reader.ReadBits(3);
                switch (element)
                {
                    case Element.SingleChannel:
                    case Element.LowFrequency:
                        reader.Skip(4);
                        var stream = new ChannelStream(ref reader, null, sampleRateIndex);
                        AddNoise(stream, null, null);
                        stream.ApplyTemporalNoiseShaping();
                        result.Add(stream);
                        break;
                    case Element.ChannelPair:
                        reader.Skip(4);
                        ReadPair(ref reader, result);
                        break;
                    case Element.DataStream:
                        SkipDataStream(ref reader);
                        break;
                    case Element.ProgramConfig:
                        SkipProgramConfig(ref reader);
                        break;
                    case Element.Fill:
                        var count = (int)reader.ReadBits(4);
                        if (count == 15) count += (int)reader.ReadBits(8) - 1;
                        reader.Skip(8 * count);
                        break;
                    case Element.End:
                        return result;
                    default:
                        throw new NotSupportedException("AAC coupling channels are not supported");
                }
            }
        }

        private void ReadPair(ref BitReader reader, List<ChannelStream> result)
        {
            WindowInfo? window = null;
            bool[,]? isMidSide = null;

            if (reader.ReadFlag()) // common_window
            {
                window = new WindowInfo(ref reader, sampleRateIndex);
                isMidSide = ReadMidSideMask(ref reader, window);
            }

            var left = new ChannelStream(ref reader, window, sampleRateIndex);
            var right = new ChannelStream(ref reader, window, sampleRateIndex);

            AddNoise(left, right, isMidSide);
            if (isMidSide is not null)
            {
                ApplyStereo(left, right, isMidSide);
            }

            left.ApplyTemporalNoiseShaping();
            right.ApplyTemporalNoiseShaping();
            result.Add(left);
            result.Add(right);
        }

        private static bool[,] ReadMidSideMask(ref BitReader reader, WindowInfo window)
        {
            const uint perBand = 1, all = 2;

            var result = new bool[window.Groups.Count, window.MaxBand];
            var type = reader.ReadBits(2);
            if (type > all) throw new InvalidDataException("Invalid AAC mid/side mask");

            for (int group = 0; group < window.Groups.Count; group++)
            {
                for (int band = 0; band < window.MaxBand; band++)
                {
                    result[group, band] = type == all || (type == perBand && reader.ReadFlag());
                }
            }
            return result;
        }

        // Noise bands only contain their energy. In mid/side bands both channels use the same noise.
        private void AddNoise(ChannelStream left, ChannelStream? right, bool[,]? isMidSide)
        {
            var states = new Dictionary<int, uint>();
            left.ForEachBand((group, band, start, length) =>
            {
                states[start] = randomState;
                FillNoise(left, group, band, start, length);
            });

            right?.ForEachBand((group, band, start, length) =>
            {
                var isCorrelated = isMidSide?[group, band] == true && left.Codebooks[group, band] == SpectralCodebook.Noise;
                var state = randomState;
                if (isCorrelated) randomState = states[start];
                FillNoise(right, group, band, start, length);
                if (isCorrelated) randomState = state;
            });
        }

        private void FillNoise(ChannelStream stream, int group, int band, int start, int length)
        {
            if (stream.Codebooks[group, band] != SpectralCodebook.Noise) return;

            var values = stream.Coefficients.AsSpan(start, length);
            var energy = 0.0;
            for (int i = 0; i < values.Length; i++)
            {
                randomState = randomState * 1664525 + 1013904223;
                values[i] = (int)randomState;
                energy += values[i] * values[i];
            }

            var scale = Math.Pow(2, stream.ScaleFactors[group, band] / 4.0) / Math.Sqrt(energy);
            for (int i = 0; i < values.Length; i++) values[i] *= scale;
        }

        private static void ApplyStereo(ChannelStream left, ChannelStream right, bool[,] isMidSide)
        {
            left.ForEachBand((group, band, start, length) =>
            {
                var l = left.Coefficients.AsSpan(start, length);
                var r = right.Coefficients.AsSpan(start, length);
                var codebook = right.Codebooks[group, band];

                if (codebook is SpectralCodebook.IntensityInPhase or SpectralCodebook.IntensityOutOfPhase)
                {
                    // The right channel is a scaled copy of the left one
                    var scale = Math.Pow(0.5, right.ScaleFactors[group, band] / 4.0);
                    if (codebook == SpectralCodebook.IntensityOutOfPhase ^ isMidSide[group, band]) scale = -scale;
                    for (int i = 0; i < length; i++) r[i] = l[i] * scale;
                }
                else if (isMidSide[group, band]
                    && codebook != SpectralCodebook.Noise
                    && left.Codebooks[group, band] != SpectralCodebook.Noise)
                {
                    for (int i = 0; i < length; i++)
                    {
                        (l[i], r[i]) = (l[i] + r[i], l[i] - r[i]);
                    }
                }
            });
        }

        private static void SkipDataStream(ref BitReader reader)
        {
            reader.Skip(4);
            var isAligned = reader.ReadFlag();
            var count = (int)reader.ReadBits(8);
            if (count == 255) count += (int)reader.ReadBits(8);
            if (isAligned) reader.AlignToByte();
            reader.Skip(8 * count);
        }

        private static void SkipProgramConfig(ref BitReader reader)
        {
            reader.Skip(4 + 2 + 4);
            var speakers = (int)(reader.ReadBits(4) + reader.ReadBits(4) + reader.ReadBits(4));
            var lowFrequency = (int)reader.ReadBits(2);
            var data = (int)reader.ReadBits(3);
            var coupling = (int)reader.ReadBits(4);
            if (reader.ReadFlag()) reader.Skip(4); // mono mixdown
            if (reader.ReadFlag()) reader.Skip(4); // stereo mixdown
            if (reader.ReadFlag()) reader.Skip(3); // matrix mixdown
            reader.Skip(5 * speakers + 4 * lowFrequency + 4 * data + 5 * coupling);
            reader.AlignToByte();
            reader.Skip(8 * (int)reader.ReadBits(8)); // comment
        }
    }
}
