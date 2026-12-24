namespace Skmr.Editor.Director.Rules
{
    /// <summary>A checked "scene ... when"</summary>
    internal record SceneRule(string Name, Expression<bool> Condition, TimeSpan MinimumDuration, TimeSpan Margin, bool IsKept)
    {
        public IEnumerable<Scene> Find(VideoTracks video)
        {
            var matches = Condition.Evaluate(video).Select(x => x == true).ToArray();
            var finder = new SceneFinder { MinimumDuration = MinimumDuration, Margin = Margin };
            return finder.Find(video.Analysis, matches).Select(x => new Scene(Name, x, IsKept));
        }
    }
}
