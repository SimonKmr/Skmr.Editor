namespace Skmr.Editor.Analyzer.Evaluation
{
    /// <summary>An interesting part of a video</summary>
    /// <param name="Score">The highest score within the scene</param>
    public readonly record struct Scene(TimeSpan Start, TimeSpan End, float Score)
    {
        public TimeSpan Duration => End - Start;
    }
}
