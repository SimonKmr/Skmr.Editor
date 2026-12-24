using Skmr.Editor.Engine.Bitstreams;
using System.Numerics;

namespace Skmr.Editor.Engine.Codecs.Aac
{
    /// <summary>
    /// Quantizes and writes the coefficients of one channel.
    /// </summary>
    internal class ChannelQuantizer
    {
        private const int ScaleFactorOffset = 100;
        private const int MaxScaleFactor = 255;
        private const int MaxScaleFactorDifference = 60;
        private const double Rounding = 0.4054;

        private readonly FrameLayout layout;
        private readonly double[] coefficients;
        private readonly double[] powers;
        private readonly int[] idealScaleFactors;
        private readonly int[] minScaleFactors;
        private readonly int[] quantized;
        private readonly int[] scaleFactors;

        /// <param name="coefficients">In the order of the layout</param>
        /// <param name="allowedNoise">Inaudible noise energy per coefficient for each band</param>
        public ChannelQuantizer(FrameLayout layout, double[] coefficients, double[] allowedNoise)
        {
            this.layout = layout;
            this.coefficients = coefficients;
            powers = coefficients.Select(x => Math.Pow(Math.Abs(x), 0.75)).ToArray();
            quantized = new int[coefficients.Length];
            scaleFactors = new int[layout.Bands.Length];
            idealScaleFactors = new int[layout.Bands.Length];
            minScaleFactors = new int[layout.Bands.Length];

            for (int i = 0; i < layout.Bands.Length; i++)
            {
                var band = layout.Bands[i];
                double sum = 0, max = 0;
                for (int k = band.Start; k < band.Start + band.Length; k++)
                {
                    sum += Math.Sqrt(Math.Abs(coefficients[k]));
                    max = Math.Max(max, Math.Abs(coefficients[k]));
                }

                if (max == 0)
                {
                    idealScaleFactors[i] = MaxScaleFactor;
                    continue;
                }

                // A step size of s creates the noise s^1.5 * |x|^0.5 * 4/27
                var step = Math.Pow(allowedNoise[i] * 27 / 4 * band.Length / sum, 2.0 / 3.0);
                idealScaleFactors[i] = ToScaleFactor(step);

                var largest = Math.Pow(SpectralCodebook.MaxEscapedValue - 1, 4.0 / 3.0);
                minScaleFactors[i] = Math.Max(0, ToScaleFactor(max / largest) + 1);
            }
        }

        private static int ToScaleFactor(double step)
        {
            return ScaleFactorOffset + (int)Math.Floor(4 * Math.Log2(step));
        }

        /// <param name="offset">Added to all scale factors, higher values need fewer bits</param>
        public void Quantize(int offset)
        {
            var highest = 0;
            for (int i = 0; i < layout.Bands.Length; i++)
            {
                scaleFactors[i] = Math.Clamp(idealScaleFactors[i] + offset, minScaleFactors[i], MaxScaleFactor);
                if (QuantizeBand(i)) highest = Math.Max(highest, scaleFactors[i]);
            }

            // Only limited differences between the bands can be stored
            for (int i = 0; i < layout.Bands.Length; i++)
            {
                if (scaleFactors[i] >= highest - MaxScaleFactorDifference) continue;
                scaleFactors[i] = highest - MaxScaleFactorDifference;
                QuantizeBand(i);
            }
        }

        private bool QuantizeBand(int index)
        {
            var band = layout.Bands[index];
            var scale = Math.Pow(2, -0.1875 * (scaleFactors[index] - ScaleFactorOffset));
            var hasValues = false;

            for (int k = band.Start; k < band.Start + band.Length; k++)
            {
                var value = (int)(powers[k] * scale + Rounding);
                quantized[k] = coefficients[k] < 0 ? -value : value;
                hasValues |= value != 0;
            }
            return hasValues;
        }

        /// <param name="writeWindow">Writes the window information of single channels</param>
        public void Write(BitWriter writer, Action<BitWriter>? writeWindow)
        {
            var codebooks = ChooseCodebooks();

            // Empty bands inside of a section need a scale factor, the previous one is the cheapest
            var first = Enumerable.Range(0, codebooks.Length).FirstOrDefault(IsNotEmpty, -1);
            var globalGain = first < 0 ? ScaleFactorOffset : scaleFactors[first];

            writer.Write((uint)globalGain, 8);
            writeWindow?.Invoke(writer);
            WriteSections(writer, codebooks);

            var previous = globalGain;
            for (int i = 0; i < codebooks.Length; i++)
            {
                if (codebooks[i] == SpectralCodebook.Zero) continue;
                var current = IsNotEmpty(i) ? scaleFactors[i] : previous;
                var symbol = current - previous + MaxScaleFactorDifference;
                writer.Write(AacTables.ScaleFactorCodes[symbol], AacTables.ScaleFactorLengths[symbol]);
                previous = current;
            }

            writer.Write(0, 3); // no pulses, temporal noise shaping or gain control

            for (int i = 0; i < codebooks.Length; i++)
            {
                if (codebooks[i] == SpectralCodebook.Zero) continue;
                WriteBand(writer, SpectralCodebook.Get(codebooks[i]), GetBand(i));
            }
        }

        private ReadOnlySpan<int> GetBand(int index)
        {
            return quantized.AsSpan(layout.Bands[index].Start, layout.Bands[index].Length);
        }

        private bool IsNotEmpty(int index) => GetBand(index).ContainsAnyExcept(0);

        // Neighboring bands with the same codebook form a section. Finds the cheapest combination.
        private int[] ChooseCodebooks()
        {
            const int count = SpectralCodebook.Escape + 1;
            var sectionCost = layout.IsShort ? 4 + 3 : 4 + 5;
            var result = new int[layout.Bands.Length];

            for (int group = 0; group < layout.Groups.Count; group++)
            {
                var firstBand = group * layout.BandsPerGroup;
                var costs = new int[count];
                var origins = new int[layout.BandsPerGroup, count];

                for (int band = 0; band < layout.BandsPerGroup; band++)
                {
                    var values = GetBand(firstBand + band);
                    var max = 0;
                    foreach (var value in values) max = Math.Max(max, Math.Abs(value));

                    var cheapest = Array.IndexOf(costs, costs.Min());
                    var next = new int[count];
                    for (int number = 0; number < count; number++)
                    {
                        var isNew = band == 0 || costs[cheapest] + sectionCost < costs[number];
                        origins[band, number] = isNew ? cheapest : number;
                        next[number] = AddCost(
                            isNew ? costs[cheapest] + sectionCost : costs[number],
                            GetBandCost(number, values, max));
                    }
                    costs = next;
                }

                var current = Array.IndexOf(costs, costs.Min());
                for (int band = layout.BandsPerGroup - 1; band >= 0; band--)
                {
                    result[firstBand + band] = current;
                    current = origins[band, current];
                }
            }
            return result;
        }

        private const int Impossible = int.MaxValue / 2;

        private static int AddCost(int left, int right) => Math.Min(Impossible, left + right);

        private static int GetBandCost(int number, ReadOnlySpan<int> values, int max)
        {
            if (number == SpectralCodebook.Zero) return max == 0 ? 0 : Impossible;

            var codebook = SpectralCodebook.Get(number);
            if (max > codebook.MaxValue && number != SpectralCodebook.Escape) return Impossible;

            var result = 1; // at least one bit for the scale factor
            var lengths = codebook.Lengths;
            for (int i = 0; i < values.Length; i += codebook.Dimension)
            {
                result += lengths[GetSymbol(codebook, values.Slice(i, codebook.Dimension))];
            }
            if (codebook.IsSigned) return result;

            foreach (var value in values)
            {
                if (value != 0) result++;
                if (number == SpectralCodebook.Escape && Math.Abs(value) >= SpectralCodebook.EscapeValue)
                {
                    result += 2 * BitOperations.Log2((uint)Math.Abs(value)) - 3;
                }
            }
            return result;
        }

        private static int GetSymbol(SpectralCodebook codebook, ReadOnlySpan<int> values)
        {
            var symbol = 0;
            foreach (var value in values)
            {
                var digit = codebook.IsSigned
                    ? value + codebook.MaxValue
                    : Math.Min(Math.Abs(value), codebook.MaxValue);
                symbol = symbol * codebook.Base + digit;
            }
            return symbol;
        }

        private void WriteSections(BitWriter writer, int[] codebooks)
        {
            var lengthBits = layout.IsShort ? 3 : 5;
            var escape = (1 << lengthBits) - 1;

            for (int group = 0; group < layout.Groups.Count; group++)
            {
                var end = (group + 1) * layout.BandsPerGroup;
                for (int start = group * layout.BandsPerGroup; start < end;)
                {
                    var length = 1;
                    while (start + length < end && codebooks[start + length] == codebooks[start]) length++;

                    writer.Write((uint)codebooks[start], 4);
                    var remaining = length;
                    for (; remaining >= escape; remaining -= escape) writer.Write((uint)escape, lengthBits);
                    writer.Write((uint)remaining, lengthBits);
                    start += length;
                }
            }
        }

        private static void WriteBand(BitWriter writer, SpectralCodebook codebook, ReadOnlySpan<int> band)
        {
            for (int i = 0; i < band.Length; i += codebook.Dimension)
            {
                var values = band.Slice(i, codebook.Dimension);
                var symbol = GetSymbol(codebook, values);
                writer.Write(codebook.Codes[symbol], codebook.Lengths[symbol]);
                if (codebook.IsSigned) continue;

                foreach (var value in values)
                {
                    if (value != 0) writer.Write(value < 0);
                }
                if (codebook.Number != SpectralCodebook.Escape) continue;

                foreach (var value in values)
                {
                    var magnitude = (uint)Math.Abs(value);
                    if (magnitude < SpectralCodebook.EscapeValue) continue;

                    // Prefix of ones for each bit above four, a zero, then the value without its highest bit
                    var bits = BitOperations.Log2(magnitude);
                    writer.Write((1u << (bits - 4 + 1)) - 2, bits - 4 + 1);
                    writer.Write(magnitude - (1u << bits), bits);
                }
            }
        }
    }
}
