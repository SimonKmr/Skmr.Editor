namespace Skmr.Editor.Director
{
    /// <param name="Scenes">All scenes, in the order of the rules and then of the video. Those of different rules can overlap</param>
    /// <param name="Clips">The parts of the video that belong to at least one scene in the film, in the order of the video and without overlaps</param>
    public record DirectorResult(IReadOnlyList<Scene> Scenes, IReadOnlyList<TimeRange> Clips)
    {
        /// <summary>To show why something was selected, in the order of the rules</summary>
        public IReadOnlyList<TrackValues> Tracks { get; init; } = [];
    }
}
