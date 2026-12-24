using Skmr.Editor.Data;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Data.Colors;

namespace Skmr.Editor.Analyzer.ComputerVision
{
    public interface IVision
    {
        /// <summary>The names of the features that it can find</summary>
        IReadOnlyList<string> FeatureNames { get; }

        public Feature[] Detect(Frame<RGB> image);
    }
}
