namespace Skmr.Editor.Analyzer.Evaluation
{
    /// <summary>Rates how interesting a picture is, based on its features.</summary>
    public interface IScoreing
    {
        /// <returns>Higher is more interesting, the <see cref="Director"/> decides from which value on</returns>
        float Evaluate(FrameInfo frame);
    }
}
