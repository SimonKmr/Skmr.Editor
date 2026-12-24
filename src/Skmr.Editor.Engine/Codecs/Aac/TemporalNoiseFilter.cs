using Skmr.Editor.Engine.Bitstreams;

namespace Skmr.Editor.Engine.Codecs.Aac
{
    /// <summary>
    /// Shapes the quantization noise over time by filtering the coefficients along the frequency.
    /// </summary>
    internal class TemporalNoiseFilter
    {
        private const int MaxLongOrder = 12;
        private const int MaxShortOrder = 7;

        private readonly int start;
        private readonly int end;
        private readonly bool isDownward;
        private readonly double[] coefficients;

        private TemporalNoiseFilter(int start, int end, bool isDownward, double[] coefficients)
        {
            this.start = start;
            this.end = end;
            this.isDownward = isDownward;
            this.coefficients = coefficients;
        }

        public static List<TemporalNoiseFilter> Read(ref BitReader reader, WindowInfo window, int sampleRateIndex)
        {
            var result = new List<TemporalNoiseFilter>();
            var isShort = window.IsShort;
            var bandLimit = Math.Min(
                window.MaxBand,
                (isShort ? AacTables.ShortTnsMaxBands : AacTables.LongTnsMaxBands)[sampleRateIndex]);

            for (int i = 0; i < (isShort ? FilterBank.ShortWindows : 1); i++)
            {
                var filterCount = reader.ReadBits(isShort ? 1 : 2);
                var resolution = filterCount > 0 ? (int)reader.ReadBits(1) + 3 : 0;
                var bottom = window.BandCount;

                for (int j = 0; j < filterCount; j++)
                {
                    var top = bottom;
                    bottom = Math.Max(0, top - (int)reader.ReadBits(isShort ? 4 : 6));

                    var order = (int)reader.ReadBits(isShort ? 3 : 5);
                    if (order == 0) continue;
                    if (order > (isShort ? MaxShortOrder : MaxLongOrder))
                    {
                        throw new InvalidDataException("Invalid order of an AAC TNS filter");
                    }

                    var isDownward = reader.ReadFlag();
                    var bits = resolution - (int)reader.ReadBits(1);
                    var reflection = new double[order];
                    for (int k = 0; k < order; k++)
                    {
                        reflection[k] = Dequantize((int)reader.ReadBits(bits), bits, resolution);
                    }

                    var offset = i * FilterBank.ShortSize;
                    result.Add(new TemporalNoiseFilter(
                        offset + window.BandOffsets[Math.Min(bottom, bandLimit)],
                        offset + window.BandOffsets[Math.Min(top, bandLimit)],
                        isDownward,
                        ToFilterCoefficients(reflection)));
                }
            }
            return result;
        }

        public void Apply(double[] spectrum)
        {
            var step = isDownward ? -1 : 1;
            var position = isDownward ? end - 1 : start;

            for (int i = 0; i < end - start; i++, position += step)
            {
                for (int j = 1; j <= Math.Min(i, coefficients.Length); j++)
                {
                    spectrum[position] -= coefficients[j - 1] * spectrum[position - j * step];
                }
            }
        }

        private static double Dequantize(int value, int bits, int resolution)
        {
            if (value >= 1 << (bits - 1)) value -= 1 << bits;
            var levels = (1 << (resolution - 1)) + (value >= 0 ? -0.5 : 0.5);
            return Math.Sin(value * Math.PI / 2 / levels);
        }

        private static double[] ToFilterCoefficients(double[] reflection)
        {
            var result = new double[reflection.Length];
            for (int i = 0; i < reflection.Length; i++)
            {
                var previous = result[..i];
                for (int j = 0; j < i; j++)
                {
                    result[j] = previous[j] + reflection[i] * previous[i - 1 - j];
                }
                result[i] = reflection[i];
            }
            return result;
        }
    }
}
