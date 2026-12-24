namespace Skmr.Editor.Director.Rules
{
    /// <summary>A checked "scene ... ="</summary>
    /// <param name="Value">How good a picture is</param>
    /// <param name="Visible">Whether a picture belongs to the scene</param>
    internal record SceneRule(string Name, Expression<float> Value, Expression<bool> Visible)
    {
        public IEnumerable<Scene> Find(VideoTracks video)
        {
            var values = Value.Evaluate(video);
            var visible = Visible.Evaluate(video);

            int next = 0;
            foreach (var range in TimeRange.Merge(video.Pictures.Where((_, i) => visible[i] == true)))
            {
                double sum = 0, seconds = 0;
                for (; next < values.Count && video.Pictures[next].Start < range.End; next++)
                {
                    if (visible[next] != true || values[next] is not { } value) continue;
                    var duration = video.Pictures[next].Duration.TotalSeconds;
                    sum += value * duration;
                    seconds += duration;
                }
                yield return new Scene(Name, range, seconds > 0 ? (float)(sum / seconds) : null, true);
            }
        }
    }
}
