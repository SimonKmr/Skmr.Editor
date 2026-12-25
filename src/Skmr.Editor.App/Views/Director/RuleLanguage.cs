using Skmr.Editor.UI.Components.Text;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>The colors of the rules. What they mean is only known by the RuleFile.</summary>
    internal partial class RuleLanguage : ITextLanguage
    {
        private static readonly TextFormat comment = new(TextColor.Comment), text = new(TextColor.Text), number = new(TextColor.Number),
            keyword = new(TextColor.Keyword), name = new(TextColor.Name);

        [GeneratedRegex("""(?<comment>//.*)|(?<text>"[^"]*"?)|(?<number>(?<!\w)\d+(\.\d+)?\w*)|(?<name>\w+(::\w*)+|\bcount\b(?=\s*\()|(?<=:\s*)(f32|i32|bool|Duration)\b)|(?<keyword>^\s*(var|track|scene|film)\b|\b(true|false)\b)""")]
        private static partial Regex Parts();

        public int Highlight(string line, int state, List<TextSpan> spans)
        {
            foreach (Match match in Parts().Matches(line))
            {
                var format = match.Groups["comment"].Success ? comment
                    : match.Groups["text"].Success ? text
                    : match.Groups["number"].Success ? number
                    : match.Groups["name"].Success ? name : keyword;
                spans.Add(new TextSpan(match.Index, match.Length, format));
            }
            return 0;
        }

        public LineContinuation Continue(string line)
        {
            var indentation = string.Concat(line.TakeWhile(char.IsWhiteSpace));
            return new LineContinuation(line.TrimEnd().EndsWith('{') ? indentation + "    " : indentation);
        }
    }
}
