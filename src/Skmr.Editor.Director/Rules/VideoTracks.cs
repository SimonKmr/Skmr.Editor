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
            // It can already be added by the calculation itself
            tracks[track] = values;
            return values;
        }

        // It stays visible until the next one. The distance can be long, for example in a recording of a screen on which nothing changes.
        private static TimeRange GetRange(VideoAnalysis analysis, int index)
            => new(analysis.Frames[index].Time, index + 1 < analysis.Frames.Count ? analysis.Frames[index + 1].Time : TimeSpan.FromTicks(Math.Max(analysis.Duration.Ticks, analysis.Frames[index].Time.Ticks)));
    }
}
