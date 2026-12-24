using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director
{
    /// <summary>Rates how interesting a picture is, based on its features.</summary>
    public interface IScoreing
    {
        /// <returns>Higher is more interesting, the <see cref="SceneFinder"/> decides from which value on</returns>
        float Evaluate(FrameInfo frame);
    }
}
