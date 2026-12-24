namespace Skmr.Editor.Director.Rules
{
    /// <summary>A value of a rule file that is meant to be changed in a UI</summary>
    /// <param name="Label">The name if the file does not contain a label</param>
    public abstract record Variable(string Name, string Label);

    /// <typeparam name="T">int, float, bool or TimeSpan</typeparam>
    /// <param name="Minimum">null if the file does not contain a range, always for bool</param>
    /// <param name="Maximum">Is still allowed itself</param>
    public record Variable<T>(string Name, string Label, T Value, T? Minimum, T? Maximum) : Variable(Name, Label) where T : struct;
}
