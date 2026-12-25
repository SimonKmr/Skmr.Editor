namespace Skmr.Editor.Director
{
    /// <summary>A track of the rules in a video</summary>
    /// <param name="Values">One for every analyzed picture, null if it is unknown. A condition is 1 or 0</param>
    public record TrackValues(string Name, IReadOnlyList<float?> Values);
}
