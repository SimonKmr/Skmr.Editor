namespace Skmr.Editor.Director.Rules
{
    /// <summary>Something that can be written at a place of a rule file</summary>
    /// <param name="Argument">A part of the text that is usually changed afterwards, null if there is none</param>
    public record Completion(string Text, string Description, string? Argument = null);

    /// <param name="StartColumn">The text from here to <paramref name="EndColumn"/> is replaced, both start at 0</param>
    public record Completions(int StartColumn, int EndColumn, IReadOnlyList<Completion> Items);
}
