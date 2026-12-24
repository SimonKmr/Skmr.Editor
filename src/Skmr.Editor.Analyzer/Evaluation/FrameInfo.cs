using Skmr.Editor.Analyzer.ComputerVision;

namespace Skmr.Editor.Analyzer.Evaluation
{
    /// <summary>What was found in a picture</summary>
    /// <param name="Time">From the beginning of the video</param>
    /// <param name="Measurements">Values by the name of the <see cref="IMeasurement"/></param>
    public record FrameInfo(TimeSpan Time, Feature[] Features, IReadOnlyDictionary<string, float> Measurements);
}
