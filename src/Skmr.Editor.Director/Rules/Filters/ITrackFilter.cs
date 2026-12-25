namespace Skmr.Editor.Director.Rules.Filters
{
    /// <summary>Changes a track, always for a whole video</summary>
    public interface ITrackFilter
    {
        /// <param name="pictures">When every picture is visible, in the order of the video</param>
        /// <param name="values">One for every picture, null if it is unknown</param>
        /// <returns>One value for every picture</returns>
        IReadOnlyList<float?> Apply(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values);

        /// <param name="values">Before the filter</param>
        /// <param name="picture">Index of the picture</param>
        /// <returns>Why this picture has its value, null if there is nothing to say</returns>
        string? Explain(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values, int picture) => null;
    }
}
