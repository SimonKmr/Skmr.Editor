namespace Skmr.Editor.Director
{
    /// <summary>A part of a video that belongs together</summary>
    /// <param name="Name">Of the rule that found it</param>
    /// <param name="IsKept">false if it is only marked and does not belong into the film</param>
    public record Scene(string Name, TimeRange Range, bool IsKept);
}
