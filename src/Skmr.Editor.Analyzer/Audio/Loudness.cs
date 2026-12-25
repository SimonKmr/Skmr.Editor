namespace Skmr.Editor.Analyzer.Audio
{
    /// <summary>
    /// How loud the sound is on average, in decibels. 0 is silence and 60 the loudest possible sound,
    /// 10 more sound about twice as loud.
    /// </summary>
    public class Loudness : ISoundMeasurement
    {
        public const string MeasurementName = "Loudness";

        /// <summary>Everything that is quieter than the maximum by this many decibels is silence</summary>
        public const float Maximum = 60;

        public string Name => MeasurementName;

        public float? Measure(ReadOnlySpan<float> samples)
        {
            if (samples.IsEmpty) return null;
            var sum = 0.0;
            foreach (var sample in samples) sum += sample * (double)sample;
            return (float)Math.Clamp(Maximum + 10 * Math.Log10(sum / samples.Length), 0, Maximum);
        }
    }
}
