using System.Collections.Generic;

namespace Skmr.Editor.UI.Components.Text
{
    /// <summary>Something that can be written at the caret</summary>
    /// <param name="Description">Shown next to it</param>
    /// <param name="Argument">A part of the text that is selected afterwards, because it is usually changed. null if there is none</param>
    public record TextCompletion(string Text, string Description, string? Argument = null);

    /// <param name="Range">What is replaced</param>
    public record TextCompletions(TextRange Range, IReadOnlyList<TextCompletion> Items);
}
