namespace Skmr.Editor.Director
{
    /// <summary>A part of a video that belongs together</summary>
    /// <param name="Name">Of the rule that found it</param>
    /// <param name="Score">The average value of the scene, higher is better. null if all of its values are unknown</param>
    /// <param name="IsInFilm">false if there was no space for it</param>
    public record Scene(string Name, TimeRange Range, float? Score, bool IsInFilm);
}
