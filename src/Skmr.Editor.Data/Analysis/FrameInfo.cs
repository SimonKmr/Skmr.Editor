namespace Skmr.Editor.Data.Analysis
{
    /// <summary>What was found in a picture</summary>
    /// <param name="Time">From the beginning of the video</param>
    /// <param name="Measurements">Values that describe the whole picture, by their name</param>
    public record FrameInfo(TimeSpan Time, Feature[] Features, IReadOnlyDictionary<string, float> Measurements);
}
