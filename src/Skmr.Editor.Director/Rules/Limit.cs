namespace Skmr.Editor.Director.Rules
{
    /// <summary>A variable that decides from which value on something is selected, it can be shown as a line in the curve</summary>
    /// <param name="Track">As written in the file, such as Track::Motion</param>
    public record Limit(string Track, string Variable, float Value);
}
