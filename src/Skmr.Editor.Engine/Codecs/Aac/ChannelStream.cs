using Skmr.Editor.Engine.Bitstreams;

namespace Skmr.Editor.Engine.Codecs.Aac
{
    /// <summary>
    /// Window information of a frame, shared by both channels of a pair with a common window.
    /// </summary>
    internal class WindowInfo
    {
        public WindowSequence Sequence { get; }
        public int Shape { get; }

        /// <summary>Number of coded scale factor bands</summary>
        public int MaxBand { get; }

        /// <summary>Number of windows in each group that share scale factors. One group for long windows.</summary>
        public IReadOnlyList<int> Groups { get; }

        public ushort[] BandOffsets { get; }
        public bool IsShort => Sequence == WindowSequence.Short;
        public int BandCount => BandOffsets.Length - 1;

        public WindowInfo(ref BitReader reader, int sampleRateIndex)
        {
            reader.Skip(1);
            Sequence = (WindowSequence)reader.ReadBits(2);
            Shape = (int)reader.ReadBits(1);
            BandOffsets = (IsShort ? AacTables.ShortBandOffsets : AacTables.LongBandOffsets)[sampleRateIndex];

            var groups = new List<int> { 1 };
            if (IsShort)
            {
                MaxBand = (int)reader.ReadBits(4);
                for (int i = 1; i < FilterBank.ShortWindows; i++)
                {
                    if (reader.ReadFlag()) groups[^1]++;
                    else groups.Add(1);
                }
            }
            else
            {
                MaxBand = (int)reader.ReadBits(6);
                if (reader.ReadFlag()) throw new NotSupportedException("AAC prediction is not part of AAC-LC");
            }
            Groups = groups;

            if (MaxBand > BandCount) throw new InvalidDataException("Invalid number of AAC scale factor bands");
        }
    }

    /// <summary>
    /// Coded data of one channel (individual_channel_stream).
    /// </summary>
    internal class ChannelStream
    {
        private const int ScaleFactorOffset = 100;
        private const int NoiseOffset = 90;
        private const int MaxPulses = 4;

        private static readonly HuffmanDecoder scaleFactorDecoder =
            new(AacTables.ScaleFactorCodes, AacTables.ScaleFactorLengths);

        private static readonly HuffmanDecoder[] spectralDecoders = AacTables.SpectralCodes
            .Select((x, i) => new HuffmanDecoder(x.Select(y => (uint)y).ToArray(), AacTables.SpectralLengths[i]))
            .ToArray();

        private static readonly double[] powers = Enumerable.Range(0, SpectralCodebook.MaxEscapedValue + 1)
            .Select(x => Math.Pow(x, 4.0 / 3.0)).ToArray();

        private readonly List<TemporalNoiseFilter> filters = new();

        public WindowInfo Window { get; }

        /// <summary>Codebook of each band, indexed by group and band</summary>
        public int[,] Codebooks { get; }

        /// <summary>Scale factor, noise energy or intensity position, depending on the codebook</summary>
        public int[,] ScaleFactors { get; }

        /// <summary>Dequantized coefficients, the short windows one after another</summary>
        public double[] Coefficients { get; } = new double[FilterBank.FrameSize];

        /// <param name="window">Null if the channel contains its own window information</param>
        public ChannelStream(ref BitReader reader, WindowInfo? window, int sampleRateIndex)
        {
            var globalGain = (int)reader.ReadBits(8);
            Window = window ?? new WindowInfo(ref reader, sampleRateIndex);
            Codebooks = new int[Window.Groups.Count, Window.MaxBand];
            ScaleFactors = new int[Window.Groups.Count, Window.MaxBand];

            ReadSections(ref reader);
            ReadScaleFactors(ref reader, globalGain);

            var pulses = reader.ReadFlag() ? ReadPulses(ref reader) : [];
            if (reader.ReadFlag()) filters = TemporalNoiseFilter.Read(ref reader, Window, sampleRateIndex);
            if (reader.ReadFlag()) throw new NotSupportedException("AAC gain control is not part of AAC-LC");

            ReadCoefficients(ref reader, pulses);
        }

        public void ApplyTemporalNoiseShaping()
        {
            foreach (var filter in filters) filter.Apply(Coefficients);
        }

        private void ReadSections(ref BitReader reader)
        {
            var lengthBits = Window.IsShort ? 3 : 5;
            var escape = (1 << lengthBits) - 1;

            for (int group = 0; group < Window.Groups.Count; group++)
            {
                for (int band = 0; band < Window.MaxBand;)
                {
                    var codebook = (int)reader.ReadBits(4);
                    if (codebook == 12) throw new InvalidDataException("Invalid AAC codebook");

                    int length = 0, part;
                    do
                    {
                        part = (int)reader.ReadBits(lengthBits);
                        length += part;
                    } while (part == escape);

                    if (length == 0 || band + length > Window.MaxBand)
                    {
                        throw new InvalidDataException("Invalid AAC section length");
                    }
                    for (int i = 0; i < length; i++) Codebooks[group, band++] = codebook;
                }
            }
        }

        private void ReadScaleFactors(ref BitReader reader, int globalGain)
        {
            var scaleFactor = globalGain;
            var noise = globalGain - NoiseOffset;
            var intensity = 0;
            var isFirstNoise = true;

            for (int group = 0; group < Window.Groups.Count; group++)
            {
                for (int band = 0; band < Window.MaxBand; band++)
                {
                    switch (Codebooks[group, band])
                    {
                        case SpectralCodebook.Zero:
                            break;
                        case SpectralCodebook.IntensityInPhase:
                        case SpectralCodebook.IntensityOutOfPhase:
                            intensity += ReadDifference(ref reader);
                            ScaleFactors[group, band] = intensity;
                            break;
                        case SpectralCodebook.Noise:
                            noise += isFirstNoise ? (int)reader.ReadBits(9) - 256 : ReadDifference(ref reader);
                            isFirstNoise = false;
                            ScaleFactors[group, band] = noise;
                            break;
                        default:
                            scaleFactor += ReadDifference(ref reader);
                            if (scaleFactor is < 0 or > 255) throw new InvalidDataException("Invalid AAC scale factor");
                            ScaleFactors[group, band] = scaleFactor;
                            break;
                    }
                }
            }
        }

        private static int ReadDifference(ref BitReader reader)
        {
            return scaleFactorDecoder.Read(ref reader) - AacTables.ScaleFactorLengths.Length / 2;
        }

        private List<(int Position, int Amplitude)> ReadPulses(ref BitReader reader)
        {
            if (Window.IsShort) throw new InvalidDataException("AAC pulses are not allowed with short windows");

            var count = (int)reader.ReadBits(2) + 1;
            var startBand = (int)reader.ReadBits(6);
            if (startBand >= Window.BandCount) throw new InvalidDataException("Invalid position of an AAC pulse");

            var result = new List<(int, int)>(MaxPulses);
            var position = (int)Window.BandOffsets[startBand];
            for (int i = 0; i < count; i++)
            {
                position += (int)reader.ReadBits(5);
                if (position >= FilterBank.FrameSize) throw new InvalidDataException("Invalid position of an AAC pulse");
                result.Add((position, (int)reader.ReadBits(4)));
            }
            return result;
        }

        private void ReadCoefficients(ref BitReader reader, List<(int Position, int Amplitude)> pulses)
        {
            var quantized = new int[FilterBank.FrameSize];
            var firstWindow = 0;

            for (int group = 0; group < Window.Groups.Count; group++)
            {
                for (int band = 0; band < Window.MaxBand; band++)
                {
                    var number = Codebooks[group, band];
                    if (number is SpectralCodebook.Zero or > SpectralCodebook.Escape) continue;

                    var codebook = SpectralCodebook.Get(number);
                    for (int i = 0; i < Window.Groups[group]; i++)
                    {
                        var start = (firstWindow + i) * FilterBank.ShortSize;
                        var end = start + Window.BandOffsets[band + 1];
                        for (int k = start + Window.BandOffsets[band]; k < end; k += codebook.Dimension)
                        {
                            ReadValues(ref reader, codebook, quantized.AsSpan(k, codebook.Dimension));
                        }
                    }
                }
                firstWindow += Window.Groups[group];
            }

            foreach (var (position, amplitude) in pulses)
            {
                quantized[position] += quantized[position] > 0 ? amplitude : -amplitude;
            }

            Dequantize(quantized);
        }

        private static void ReadValues(ref BitReader reader, SpectralCodebook codebook, Span<int> values)
        {
            var symbol = spectralDecoders[codebook.Number - 1].Read(ref reader);
            for (int i = values.Length - 1; i >= 0; i--)
            {
                values[i] = symbol % codebook.Base - (codebook.IsSigned ? codebook.MaxValue : 0);
                symbol /= codebook.Base;
            }
            if (codebook.IsSigned) return;

            // All signs are stored before the escaped values
            Span<bool> isNegative = stackalloc bool[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                isNegative[i] = values[i] != 0 && reader.ReadFlag();
            }

            for (int i = 0; i < values.Length; i++)
            {
                if (codebook.Number == SpectralCodebook.Escape && values[i] == SpectralCodebook.EscapeValue)
                {
                    var bits = 4;
                    while (reader.ReadFlag()) bits++;
                    if (bits > 12) throw new InvalidDataException("Invalid AAC coefficient");
                    values[i] = (1 << bits) + (int)reader.ReadBits(bits);
                }
                if (isNegative[i]) values[i] = -values[i];
            }
        }

        private void Dequantize(int[] quantized)
        {
            ForEachBand((group, band, start, length) =>
            {
                // Bands without own codebook can still contain pulses
                if (Codebooks[group, band] is SpectralCodebook.Zero or > SpectralCodebook.Escape) return;

                var gain = Math.Pow(2, (ScaleFactors[group, band] - ScaleFactorOffset) / 4.0);
                for (int i = start; i < start + length; i++)
                {
                    var value = quantized[i];
                    if (value == 0) continue;
                    var magnitude = Math.Abs(value);
                    var power = magnitude < powers.Length ? powers[magnitude] : Math.Pow(magnitude, 4.0 / 3.0);
                    Coefficients[i] = Math.Sign(value) * power * gain;
                }
            });
        }

        /// <summary>
        /// Calls the action with group, band, first coefficient and length for each window.
        /// </summary>
        public void ForEachBand(Action<int, int, int, int> action)
        {
            var window = 0;
            for (int group = 0; group < Window.Groups.Count; group++)
            {
                for (int i = 0; i < Window.Groups[group]; i++, window++)
                {
                    for (int band = 0; band < Window.MaxBand; band++)
                    {
                        var start = Window.BandOffsets[band];
                        action(group, band, window * FilterBank.ShortSize + start, Window.BandOffsets[band + 1] - start);
                    }
                }
            }
        }
    }
}
