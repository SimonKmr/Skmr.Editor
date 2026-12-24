using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>The tracks of a video that were already calculated during an evaluation</summary>
    internal class VideoTracks(VideoAnalysis analysis)
    {
        private readonly Dictionary<Expression, object> tracks = [];

        public VideoAnalysis Analysis => analysis;

        /// <summary>When every picture is visible</summary>
        public IReadOnlyList<TimeRange> Pictures { get; } = Enumerable.Range(0, analysis.Frames.Count).Select(i => GetRange(analysis, i)).ToArray();

        public IReadOnlyList<T?> GetOrAdd<T>(Expression<T> track, Func<IReadOnlyList<T?>> calculate) where T : struct
        {
            if (tracks.TryGetValue(track, out var known)) return (IReadOnlyList<T?>)known;
            var values = calculate();
            tracks.Add(track, values);
            return values;
        }

        // A picture is valid until the next one. The interval alone is not enough, at 23.976 fps for example the pictures
        // are slightly further apart. Where pictures are missing, a gap stays.
        private static TimeRange GetRange(VideoAnalysis analysis, int index)
        {
            var start = analysis.Frames[index].Time;
            var isLast = index + 1 == analysis.Frames.Count;
            var end = isLast ? analysis.Duration : analysis.Frames[index + 1].Time;
            var maximum = start + analysis.Interval * (isLast ? 1 : 2);
            return new TimeRange(start, end < maximum ? end : maximum);
        }
    }
}
