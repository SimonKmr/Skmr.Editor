namespace Skmr.Editor.Director.Rules
{
    /// <summary>Changes a track, always for a whole video</summary>
    public interface ITrackFilter
    {
        /// <param name="times">Of the pictures, in the order of the video</param>
        /// <param name="values">One for every picture, null if it is unknown</param>
        /// <returns>One value for every picture</returns>
        IReadOnlyList<float?> Apply(IReadOnlyList<TimeSpan> times, IReadOnlyList<float?> values);
    }
}
