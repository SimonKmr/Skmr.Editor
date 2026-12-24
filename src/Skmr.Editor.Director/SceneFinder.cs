using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director
{
    /// <summary>Combines matching pictures to connected parts of the video</summary>
    public class SceneFinder
    {
        /// <summary>Shorter parts are left out, measured without the margin</summary>
        public TimeSpan MinimumDuration { get; init; }

        /// <summary>Added before and after every part, a negative margin makes them smaller</summary>
        public TimeSpan Margin { get; init; }

        /// <param name="matches">For every picture of the analysis whether it belongs to a scene</param>
        /// <returns>In the order of the video, without overlaps</returns>
        public IReadOnlyList<TimeRange> Find(VideoAnalysis analysis, IReadOnlyList<bool> matches)
        {
            var pictures = Enumerable.Range(0, analysis.Frames.Count).Where(i => matches[i]).Select(i => GetRange(analysis, i));

            var withMargin = TimeRange.Merge(pictures)
                .Where(x => x.Duration >= MinimumDuration)
                .Select(x => new TimeRange(Max(x.Start - Margin, TimeSpan.Zero), Min(x.End + Margin, analysis.Duration)))
                .Where(x => x.Duration > TimeSpan.Zero);

            return TimeRange.Merge(withMargin);
        }

        // A picture is valid until the next one. The interval alone is not enough, at 23.976 fps for example the pictures
        // are slightly further apart. Where pictures are missing, a gap stays.
        private static TimeRange GetRange(VideoAnalysis analysis, int index)
        {
            var start = analysis.Frames[index].Time;
            var end = index + 1 < analysis.Frames.Count
                ? Min(analysis.Frames[index + 1].Time, start + 2 * analysis.Interval)
                : Min(start + analysis.Interval, analysis.Duration);
            return new TimeRange(start, end);
        }

        private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
        private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    }
}
