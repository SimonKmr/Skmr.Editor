using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director
{
    /// <summary>
    /// The score is 1 if the value is within the limits, otherwise 0. For example little motion for calm
    /// shots, or a lot of motion for hectic ones.
    /// </summary>
    public class MeasurementScoring(string name) : IScoreing
    {
        public float Minimum { get; set; } = float.MinValue;
        public float Maximum { get; set; } = float.MaxValue;

        public float Evaluate(FrameInfo frame)
        {
            return frame.Measurements.TryGetValue(name, out var value) && value >= Minimum && value <= Maximum ? 1 : 0;
        }
    }
}
