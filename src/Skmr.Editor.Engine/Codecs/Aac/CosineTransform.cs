using System.Numerics;

namespace Skmr.Editor.Engine.Codecs.Aac
{
    /// <summary>
    /// DCT-IV, calculated with a complex FFT of half the size.
    /// </summary>
    internal class CosineTransform
    {
        private readonly int size;
        private readonly Complex[] twiddles;
        private readonly Complex[] roots;
        private readonly int[] reversed;
        private readonly Complex[] buffer;

        /// <param name="size">Power of two</param>
        public CosineTransform(int size)
        {
            this.size = size;
            var half = size / 2;
            buffer = new Complex[half];
            twiddles = new Complex[half];
            roots = new Complex[half / 2];
            reversed = new int[half];

            for (int i = 0; i < half; i++)
            {
                twiddles[i] = Complex.FromPolarCoordinates(1, -Math.PI * (8 * i + 1) / (8 * size));
                reversed[i] = i == 0 ? 0 : reversed[i / 2] / 2 | (i % 2 == 0 ? 0 : half / 2);
            }
            for (int i = 0; i < roots.Length; i++)
            {
                roots[i] = Complex.FromPolarCoordinates(1, -2 * Math.PI * i / half);
            }
        }

        public void Transform(Span<double> data)
        {
            for (int i = 0; i < buffer.Length; i++)
            {
                buffer[reversed[i]] = new Complex(data[2 * i], data[size - 1 - 2 * i]) * twiddles[i];
            }

            for (int length = 1; length < buffer.Length; length *= 2)
            {
                var step = roots.Length / length;
                for (int start = 0; start < buffer.Length; start += 2 * length)
                {
                    for (int i = 0; i < length; i++)
                    {
                        var a = buffer[start + i];
                        var b = buffer[start + i + length] * roots[i * step];
                        buffer[start + i] = a + b;
                        buffer[start + i + length] = a - b;
                    }
                }
            }

            for (int i = 0; i < buffer.Length; i++)
            {
                var value = buffer[i] * twiddles[i];
                data[2 * i] = value.Real;
                data[size - 1 - 2 * i] = -value.Imaginary;
            }
        }
    }
}
