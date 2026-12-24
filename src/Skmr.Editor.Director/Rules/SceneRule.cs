namespace Skmr.Editor.Director.Rules
{
    /// <summary>A checked "scene ... ="</summary>
    /// <param name="Value">Pictures with a value above 0 belong to the scene</param>
    internal record SceneRule(string Name, Expression<float> Value)
    {
        public IEnumerable<Scene> Find(VideoTracks video) => Selection.GetRanges(video.Pictures, Value.Evaluate(video)).Select(x => new Scene(Name, x));
    }
}
