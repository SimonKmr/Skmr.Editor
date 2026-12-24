using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;

namespace Skmr.Editor.Analyzer.ComputerVision
{
    /// <summary>
    /// How much the picture changed since the previous one, in percent of the brightness. About 0 for a camera that
    /// does not move, cuts and hectic movements have high values. Depends on the interval between the pictures.
    /// </summary>
    public class Motion : IMeasurement
    {
        public const string MeasurementName = "Motion";

        // Averages of larger areas do not contain the noise of the camera
        private const int Columns = 64;
        private const int Rows = 36;

        private float[]? previous;

        public string Name => MeasurementName;

        public float? Measure(Frame<RGB> image)
        {
            var current = GetBrightness(image);
            var last = previous;
            previous = current;
            if (last is null) return null;

            var sum = 0f;
            for (int i = 0; i < current.Length; i++) sum += Math.Abs(current[i] - last[i]);
            return sum / current.Length * 100 / 255;
        }

        private static float[] GetBrightness(Frame<RGB> image)
        {
            var sums = new float[Columns * Rows];
            var counts = new int[Columns * Rows];
            var pixels = image.GetSpan();

            for (int y = 0; y < image.Height; y++)
            {
                var row = pixels.Slice(y * image.Width, image.Width);
                var cells = y * Rows / image.Height * Columns;
                for (int x = 0; x < row.Length; x++)
                {
                    var cell = cells + x * Columns / image.Width;
                    sums[cell] += 0.299f * row[x].r + 0.587f * row[x].g + 0.114f * row[x].b;
                    counts[cell]++;
                }
            }

            for (int i = 0; i < sums.Length; i++) sums[i] /= Math.Max(1, counts[i]);
            return sums;
        }
    }
}
