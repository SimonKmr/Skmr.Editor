namespace Skmr.Editor.Director
{
    /// <summary>A part of a video that belongs together</summary>
    /// <param name="Name">Of the rule that found it</param>
    public record Scene(string Name, TimeRange Range);
}
