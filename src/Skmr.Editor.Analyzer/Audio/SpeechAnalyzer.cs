namespace Skmr.Editor.Analyzer.Audio
{
    /// <summary>Finds the part of a recording in which somebody speaks.</summary>
    public static class SpeechAnalyzer
    {
        // Compared to the loudest and to the quietest parts of the recording
        private const double MinimumVolume = 0.05;
        private const double MinimumNoiseRatio = 2.5;

        // Otherwise the noise is so loud that quiet words can not be distinguished from it. Too much is better than a missing word.
        private const double MaximumThreshold = 0.25;

        // Single noises are shorter, for example of the key that ends the recording
        private const double MinimumSeconds = 0.15;
        private const double MinimumDensity = 0.6;

        // The first and last sounds of a sentence can be very quiet
        private const double SecondsBefore = 0.2;
        private const double SecondsAfter = 0.3;

        /// <param name="levels">The loudest sample of every part of the recording, from 0 to 1</param>
        /// <returns>First part with speech and the first one after it, the whole recording if it is not clear</returns>
        public static (int Start, int End) FindSpeech(IReadOnlyList<float> levels, int levelsPerSecond)
        {
            var whole = (0, levels.Count);
            var length = Math.Max(1, (int)(MinimumSeconds * levelsPerSecond));
            if (levels.Count <= length) return whole;

            var sorted = levels.Order().ToArray();
            var noise = sorted[sorted.Length / 10];
            var loudest = sorted[sorted.Length * 98 / 100];
            var threshold = Math.Max(loudest * MinimumVolume, noise * MinimumNoiseRatio);
            if (threshold == 0 || threshold > loudest * MaximumThreshold) return whole;

            // Whether enough of the parts beginning at each one are loud
            int first = -1, last = -1;
            var count = 0;
            for (int i = 0; i < levels.Count; i++)
            {
                if (levels[i] > threshold) count++;
                if (i >= length && levels[i - length] > threshold) count--;
                if (i < length - 1 || count < length * MinimumDensity) continue;
                // Without the quiet parts at the borders
                if (first < 0) first = Enumerable.Range(i - length + 1, length).First(x => levels[x] > threshold);
                last = Enumerable.Range(i - length + 1, length).Last(x => levels[x] > threshold) + 1;
            }
            if (first < 0) return whole;
            return (Math.Max(0, first - (int)(SecondsBefore * levelsPerSecond)), Math.Min(levels.Count, last + (int)(SecondsAfter * levelsPerSecond)));
        }
    }
}
