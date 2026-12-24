namespace Skmr.Editor.Director.Rules
{
    /// <summary>A checked "scene ... ="</summary>
    /// <param name="Visible">Whether a picture belongs to the scene</param>
    internal record SceneRule(string Name, Expression<bool> Visible)
    {
        public IEnumerable<Scene> Find(VideoTracks video) => 
            TimeRange.Merge(video.Pictures.Zip(Visible.Evaluate(video)).Where(x => x.Second == true).Select(x => x.First)).Select(x => new Scene(Name, x));
    }
}
