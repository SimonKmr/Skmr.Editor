using System.Text.RegularExpressions;

namespace Skmr.Editor.MotionGraphics.UI.Writing.Markdown
{
    /// <summary>How the lines of the different blocks begin, used by the editor and the view</summary>
    internal static partial class MarkdownLine
    {
        /// <summary>1: number signs, the text follows after the match</summary>
        [GeneratedRegex(@"^ {0,3}(#{1,6})(?:[ \t]+|$)")]
        public static partial Regex Heading();

        [GeneratedRegex(@"^ {0,3}>[ \t]?")]
        public static partial Regex Quote();

        /// <summary>1: indentation, 2: marker, 3: space, 4: box of a task</summary>
        [GeneratedRegex(@"^([ \t]*)([-*+]|\d{1,9}[.)])([ \t]+|$)(\[[ xX]\](?:[ \t]+|$))?")]
        public static partial Regex Item();

        /// <summary>1: characters, 2: language</summary>
        [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})[ \t]*([^`]*)$")]
        public static partial Regex Fence();

        [GeneratedRegex(@"^ {0,3}([-*_])[ \t]*(?:\1[ \t]*){2,}$")]
        public static partial Regex Divider();

        /// <param name="open">The characters with which the code began</param>
        public static bool IsClosingFence(string line, string open)
            => Fence().Match(line) is { Success: true } match && match.Groups[2].Length == 0 && match.Groups[1].Value.StartsWith(open);
    }
}
