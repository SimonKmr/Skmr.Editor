namespace Skmr.Editor.Engine.Codecs.Aac
{
    /// <summary>
    /// Converts between samples and frequency coefficients. The windows of neighboring frames overlap by half.
    /// </summary>
    internal class FilterBank
    {
        public const int FrameSize = 1024;
        public const int ShortSize = 128;
        public const int ShortWindows = 8;

        // The short windows are in the middle of the frame
        private const int ShortStart = (FrameSize - ShortSize) / 2;

        // Rising halves of the windows, indexed by the window shape: sine or Kaiser-Bessel
        private static readonly double[][] longSlopes = [CreateSine(FrameSize), CreateKaiserBessel(FrameSize, 4)];
        private static readonly double[][] shortSlopes = [CreateSine(ShortSize), CreateKaiserBessel(ShortSize, 6)];
        private static readonly double[][] transitionSlopes = shortSlopes.Select(CreateTransition).ToArray();

        private readonly CosineTransform longTransform = new(FrameSize);
        private readonly CosineTransform shortTransform = new(ShortSize);
        private readonly double[] output = new double[2 * FrameSize];

        /// <param name="input">Previous and current block</param>
        public void Forward(ReadOnlySpan<double> input, Span<double> coefficients, WindowSequence sequence)
        {
            if (sequence != WindowSequence.Short)
            {
                Forward(longTransform, input, coefficients, GetLeft(sequence, 0), GetRight(sequence, 0));
                return;
            }

            for (int i = 0; i < ShortWindows; i++)
            {
                Forward(
                    shortTransform,
                    input.Slice(ShortStart + i * ShortSize, 2 * ShortSize),
                    coefficients.Slice(i * ShortSize, ShortSize),
                    shortSlopes[0], shortSlopes[0]);
            }
        }

        /// <param name="overlap">Second half of the previous frame, replaced by the one of this frame</param>
        public void Inverse(
            Span<double> coefficients, Span<double> samples, double[] overlap,
            WindowSequence sequence, int shape, int previousShape)
        {
            Array.Clear(output);
            if (sequence != WindowSequence.Short)
            {
                Inverse(longTransform, coefficients, output, GetLeft(sequence, previousShape), GetRight(sequence, shape));
            }
            else
            {
                for (int i = 0; i < ShortWindows; i++)
                {
                    Inverse(
                        shortTransform,
                        coefficients.Slice(i * ShortSize, ShortSize),
                        output.AsSpan(ShortStart + i * ShortSize, 2 * ShortSize),
                        shortSlopes[i == 0 ? previousShape : shape], shortSlopes[shape]);
                }
            }

            for (int i = 0; i < FrameSize; i++)
            {
                samples[i] = output[i] + overlap[i];
                overlap[i] = output[FrameSize + i];
            }
        }

        private static double[] GetLeft(WindowSequence sequence, int shape)
        {
            return sequence == WindowSequence.Stop ? transitionSlopes[shape] : longSlopes[shape];
        }

        private static double[] GetRight(WindowSequence sequence, int shape)
        {
            return sequence == WindowSequence.Start ? transitionSlopes[shape] : longSlopes[shape];
        }

        // With the input split into the quarters a, b, c, d the MDCT is the DCT-IV of (-c_r - d, a - b_r)
        private static void Forward(
            CosineTransform transform, ReadOnlySpan<double> input, Span<double> coefficients, double[] left, double[] right)
        {
            var size = coefficients.Length;
            var half = size / 2;

            for (int i = 0; i < half; i++)
            {
                var a = input[i] * left[i];
                var b = input[size - 1 - i] * left[size - 1 - i];
                var c = input[size + half - 1 - i] * right[half + i];
                var d = input[size + half + i] * right[half - 1 - i];
                coefficients[i] = 2 * (-c - d);
                coefficients[half + i] = 2 * (a - b);
            }
            transform.Transform(coefficients);
        }

        private static void Inverse(
            CosineTransform transform, Span<double> coefficients, Span<double> output, double[] left, double[] right)
        {
            var size = coefficients.Length;
            var half = size / 2;
            transform.Transform(coefficients);

            for (int i = 0; i < half; i++)
            {
                var first = coefficients[i] / size;
                var second = coefficients[half + i] / size;
                output[i] += second * left[i];
                output[size - 1 - i] -= second * left[size - 1 - i];
                output[size + half - 1 - i] -= first * right[half + i];
                output[size + half + i] -= first * right[half - 1 - i];
            }
        }

        private static double[] CreateSine(int size)
        {
            return Enumerable.Range(0, size).Select(x => Math.Sin(Math.PI * (x + 0.5) / (2 * size))).ToArray();
        }

        private static double[] CreateKaiserBessel(int size, double alpha)
        {
            var kernel = Enumerable.Range(0, size + 1)
                .Select(x => Bessel(Math.PI * alpha * Math.Sqrt(1 - Math.Pow(2.0 * x / size - 1, 2))))
                .ToArray();
            var total = kernel.Sum();

            var sum = 0.0;
            return kernel.Take(size).Select(x => Math.Sqrt((sum += x) / total)).ToArray();
        }

        // Modified Bessel function of the first kind, order zero
        private static double Bessel(double x)
        {
            double result = 1, term = 1;
            for (int i = 1; term > result * 1e-16; i++)
            {
                term *= x / 2 / i * (x / 2 / i);
                result += term;
            }
            return result;
        }

        private static double[] CreateTransition(double[] shortSlope)
        {
            var result = new double[FrameSize];
            shortSlope.CopyTo(result, ShortStart);
            Array.Fill(result, 1, ShortStart + ShortSize, ShortStart);
            return result;
        }
    }
}
