using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>The tracks of a video that were already calculated during an evaluation</summary>
    internal class VideoTracks(VideoAnalysis analysis)
    {
        private readonly Dictionary<Expression, object> tracks = [];

        public VideoAnalysis Analysis => analysis;
        public IReadOnlyList<TimeSpan> Times { get; } = analysis.Frames.Select(x => x.Time).ToArray();

        public IReadOnlyList<T?> GetOrAdd<T>(Expression<T> track, Func<IReadOnlyList<T?>> calculate) where T : struct
        {
            if (tracks.TryGetValue(track, out var known)) return (IReadOnlyList<T?>)known;
            var values = calculate();
            tracks.Add(track, values);
            return values;
        }
    }
}
