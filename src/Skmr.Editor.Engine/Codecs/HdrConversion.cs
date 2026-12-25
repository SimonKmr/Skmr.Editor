using System.Collections.Concurrent;

namespace Skmr.Editor.Engine.Codecs
{
    /// <summary>
    /// Converts HDR videos to the colors of normal screens. The brightness is reduced in the same way as iPhones do it
    /// when they share such a video, which was measured by comparing both files.
    /// </summary>
    internal sealed unsafe class HdrConversion
    {
        // Measured, the average difference to the video of the iPhone is 2 of 255
        private const double Exponent = 0.85, Gain = 1.1, Gamma = 2.05;

        // HLG screens with this brightness make pictures brighter by this exponent, which is not included in the video
        private const double ReferenceBrightness = 1000, SystemGamma = 1.2;

        // How much the primaries of BT.2020 contribute to the brightness, HDR videos always use them
        private const float LuminanceRed = 0.2627f, LuminanceGreen = 0.678f, LuminanceBlue = 0.0593f;

        private const int LightSteps = 4096;

        private static readonly ConcurrentDictionary<(ColorTransfer, bool), HdrConversion> conversions = new();

        /// <summary>Light of the scene for values from 0 to 1</summary>
        private readonly float[] light = new float[LightSteps + 1];
        private readonly LogarithmicTable<float> scales;
        private readonly LogarithmicTable<byte> encoded;

        public static HdrConversion Get(ColorFormat format)
        {
            return conversions.GetOrAdd((format.Transfer, format.IsFullRange), x => new HdrConversion(x.Item1 == ColorTransfer.Pq));
        }

        private HdrConversion(bool isPq)
        {
            for (int i = 0; i < light.Length; i++)
            {
                var value = i / (double)LightSteps;
                light[i] = (float)(isPq ? GetPqLight(value) : GetHlgLight(value));
            }

            // PQ contains the light of the screen. What is brighter than the reference stays white.
            var exponent = isPq ? Exponent / SystemGamma : Exponent;
            scales = new(-24, 4, 64, x => (float)(Gain * Math.Pow(Math.Min(x, 1), exponent) / x));
            encoded = new(-17, 0, 512, x => (byte)Math.Round(255 * Math.Pow(x, 1 / Gamma)));
        }

        // ITU-R BT.2100
        private static double GetHlgLight(double value)
        {
            const double a = 0.17883277, b = 0.28466892, c = 0.55991073;
            return value <= 0.5 ? value * value / 3 : (Math.Exp((value - c) / a) + b) / 12;
        }

        private static double GetPqLight(double value)
        {
            const double m1 = 2610.0 / 16384, m2 = 2523.0 / 32, c1 = 3424.0 / 4096, c2 = 2413.0 / 128, c3 = 2392.0 / 128;
            var power = Math.Pow(value, 1 / m2);
            return 10000 / ReferenceBrightness * Math.Pow(Math.Max(power - c1, 0) / (c2 - c3 * power), 1 / m1);
        }

        /// <summary>Converts a row and writes blue, green, red and alpha.</summary>
        /// <param name="step">Bytes between two pixels of the target</param>
        public void ConvertRow(ushort* y, ushort* u, ushort* v, int chromaShift, int bitDepth, ColorFormat format, int width, byte* target, long step)
        {
            var (kr, kg, kb) = format.GetWeights();
            var one = (float)(1 << (bitDepth - 8));
            var neutral = 128 * one;
            var black = format.IsFullRange ? 0 : 16 * one;
            var scaleY = LightSteps / (format.IsFullRange ? 256 * one - 1 : 219 * one);
            var scaleC = LightSteps / (format.IsFullRange ? 256 * one - 1 : 224 * one);

            var rv = (float)(2 * (1 - kr)) * scaleC;
            var bu = (float)(2 * (1 - kb)) * scaleC;
            var gu = (float)(2 * (1 - kb) * kb / kg) * scaleC;
            var gv = (float)(2 * (1 - kr) * kr / kg) * scaleC;

            fixed (float* lights = light)
            {
                for (int x = 0; x < width; x++, target += step)
                {
                    var luma = (y[x] - black) * scaleY + 0.5f;
                    var cb = u[x >> chromaShift] - neutral;
                    var cr = v[x >> chromaShift] - neutral;

                    var r = lights[GetStep(luma + rv * cr)];
                    var g = lights[GetStep(luma - gu * cb - gv * cr)];
                    var b = lights[GetStep(luma + bu * cb)];

                    // The same factor for all colors, so that they do not change
                    var scale = scales[LuminanceRed * r + LuminanceGreen * g + LuminanceBlue * b];
                    r *= scale;
                    g *= scale;
                    b *= scale;

                    // From BT.2020 to BT.709
                    target[0] = encoded[-0.018151f * r - 0.100579f * g + 1.118730f * b];
                    target[1] = encoded[-0.124550f * r + 1.132900f * g - 0.008349f * b];
                    target[2] = encoded[1.660491f * r - 0.587641f * g - 0.072850f * b];
                    target[3] = 255;
                }
            }
        }

        private static int GetStep(float value) => (int)MathF.Min(MathF.Max(value, 0), LightSteps);

        /// <summary>
        /// Results of a function for positive numbers. The steps are proportional to the number, therefore small ones are as exact as large ones.
        /// </summary>
        private sealed class LogarithmicTable<T>
        {
            // Of the memory layout of numbers with 32 bits
            private const int FractionBits = 23, ExponentOffset = 127;

            private readonly T[] values;
            private readonly int shift;
            private readonly int first;
            private readonly float minimum, maximum;

            /// <param name="minimum">Exponent of the smallest number, which is also used for everything below it</param>
            /// <param name="maximum">Exponent of the largest number</param>
            /// <param name="steps">Between a number and its double, has to be a power of two</param>
            public LogarithmicTable(int minimum, int maximum, int steps, Func<double, T> function)
            {
                shift = FractionBits - (int)Math.Log2(steps);
                first = (minimum + ExponentOffset) << (FractionBits - shift);
                (this.minimum, this.maximum) = (MathF.ScaleB(1, minimum), MathF.ScaleB(1, maximum));
                values = new T[(maximum - minimum) * steps + 1];
                for (int i = 0; i < values.Length - 1; i++)
                {
                    // In the middle of all numbers that have this index
                    values[i] = function(BitConverter.Int32BitsToSingle(((first + i) << shift) + (1 << (shift - 1))));
                }
                values[^1] = function(this.maximum);
            }

            public T this[float number]
            {
                get
                {
                    number = MathF.Min(MathF.Max(number, minimum), maximum);
                    return values[(BitConverter.SingleToInt32Bits(number) >> shift) - first];
                }
            }
        }
    }
}
