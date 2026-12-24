namespace Skmr.Editor.Engine.Audio
{
    /// <summary>
    /// Converts between sample rates with a windowed sinc filter. Does not keep any state, therefore
    /// parts that are converted separately fit together exactly.
    /// </summary>
    internal class Resampler
    {
        private const int FilterRadius = 48;
        private const double KaiserBeta = 8.6; // about 90 dB
        private const double Cutoff = 0.945; // relative to the highest frequency, so that nothing is mirrored

        // Every output sample is at numerator / denominator source samples
        private readonly long numerator;
        private readonly long denominator;
        private readonly int radius;

        // One filter for each possible position between two source samples
        private readonly float[][] filters;

        public Resampler(int sourceRate, int targetRate)
        {
            var divisor = GetGreatestCommonDivisor(sourceRate, targetRate);
            numerator = sourceRate / divisor;
            denominator = targetRate / divisor;

            var scale = Math.Min(1, targetRate / (double)sourceRate);
            radius = (int)Math.Ceiling(FilterRadius / scale);

            filters = new float[denominator][];
            for (int i = 0; i < filters.Length; i++) filters[i] = CreateFilter(i / (double)denominator, Cutoff * scale);
        }

        private float[] CreateFilter(double offset, double cutoff)
        {
            var result = new double[radius * 2];
            for (int i = 0; i < result.Length; i++)
            {
                var x = i - radius + 1 - offset;
                var sinc = x == 0 ? 1 : Math.Sin(Math.PI * cutoff * x) / (Math.PI * cutoff * x);
                var edge = Math.Min(1, Math.Abs(x) / radius);
                result[i] = sinc * Bessel(KaiserBeta * Math.Sqrt(1 - edge * edge));
            }

            // The volume stays the same for every position
            var sum = result.Sum();
            return Array.ConvertAll(result, x => (float)(x / sum));
        }

        /// <returns>First sample and number of samples that are needed for the output</returns>
        public (long Start, int Count) GetSourceRange(long position, int count)
        {
            var first = FloorDivide(position * numerator, denominator) - radius + 1;
            var last = FloorDivide((position + count - 1) * numerator, denominator) + radius;
            return (first, (int)(last - first + 1));
        }

        public void Convert(ReadOnlySpan<float> source, long sourceStart, long position, Span<float> destination, int channels)
        {
            for (int i = 0; i < destination.Length / channels; i++)
            {
                var time = (position + i) * numerator;
                var index = FloorDivide(time, denominator);
                var filter = filters[time - index * denominator];
                var input = source[((int)(index - radius + 1 - sourceStart) * channels)..];

                for (int channel = 0; channel < channels; channel++)
                {
                    var sum = 0f;
                    for (int j = 0; j < filter.Length; j++) sum += filter[j] * input[j * channels + channel];
                    destination[i * channels + channel] = sum;
                }
            }
        }

        private static long FloorDivide(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        private static int GetGreatestCommonDivisor(int a, int b) => b == 0 ? a : GetGreatestCommonDivisor(b, a % b);

        // Modified Bessel function of the first kind
        private static double Bessel(double x)
        {
            double sum = 1, term = 1;
            for (int i = 1; term > sum * 1e-12; i++)
            {
                term *= x / (2 * i) * (x / (2 * i));
                sum += term;
            }
            return sum;
        }
    }
}
