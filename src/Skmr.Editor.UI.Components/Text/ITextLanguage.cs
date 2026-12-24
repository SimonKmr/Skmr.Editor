using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.UI.Components.Text
{
    /// <summary>What a part of the text means, the editor chooses the color.</summary>
    public enum TextColor { Normal, Dim, Accent, Keyword, Name, Number, Text, Comment }

    /// <param name="Scale">Size compared to the rest of the text</param>
    public record TextFormat(TextColor Color = TextColor.Normal, bool IsBold = false, bool IsItalic = false, bool IsStruck = false, bool IsCode = false, double Scale = 1);

    /// <summary>A part of a line with its own format</summary>
    public readonly record struct TextSpan(int Start, int Length, TextFormat Format);

    /// <param name="Prefix">What the next line begins with, such as the indentation</param>
    /// <param name="IsEmpty">The line contains nothing but the prefix, so that Enter removes it instead</param>
    public record LineContinuation(string Prefix, bool IsEmpty = false);

    /// <summary>
    /// Everything the editor has to know about a language. The text is read line by line, so that only
    /// the changed lines have to be read again.
    /// </summary>
    public interface ITextLanguage
    {
        /// <param name="state">What the previous line returned, 0 for the first one. For everything that is longer than a line.</param>
        /// <param name="spans">Receives the formats in their order and without overlaps. Everything else is normal text.</param>
        int Highlight(string line, int state, List<TextSpan> spans);

        /// <summary>Called for the line in which Enter is pressed.</summary>
        LineContinuation Continue(string line) => new(string.Concat(line.TakeWhile(char.IsWhiteSpace)));

        /// <summary>Keys that put something around the selection together with Ctrl, such as ** for B. It consists of one repeated character.</summary>
        IReadOnlyDictionary<char, string> Enclosings => new Dictionary<char, string>();
    }

    public class PlainText : ITextLanguage
    {
        public int Highlight(string line, int state, List<TextSpan> spans) => 0;
    }
}
