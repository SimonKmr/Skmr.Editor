using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;

namespace Skmr.Editor.Analyzer.ComputerVision
{
    /// <summary>
    /// Describes a whole picture with a number, in contrast to <see cref="IVision"/>, which finds things at certain positions.
    /// An instance belongs to one video, because it can compare the pictures.
    /// </summary>
    public interface IMeasurement
    {
        string Name { get; }

        /// <summary>Called for all pictures in the order of the video.</summary>
        /// <returns>null if there is no value for this picture</returns>
        float? Measure(Frame<RGB> image);
    }
}
