namespace Skmr.Editor.Analyzer.Evaluation
{
    /// <summary>The score is the number of features with this name.</summary>
    public class FeatureCountScoring(string name = "Healthbar") : IScoreing
    {
        public float Evaluate(FrameInfo frame) => frame.Features.Count(x => x.Name == name);
    }
}
