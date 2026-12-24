using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director
{
    /// <summary>The score is the number of features with this name.</summary>
    public class FeatureCountScoring(string name = "Healthbar") : IScoreing
    {
        public float Evaluate(FrameInfo frame) => frame.Features.Count(x => x.Name == name);
    }
}
