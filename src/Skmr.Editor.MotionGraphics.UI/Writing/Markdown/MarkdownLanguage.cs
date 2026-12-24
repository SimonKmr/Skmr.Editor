using System.Collections.Generic;
using System.Globalization;

namespace Skmr.Editor.MotionGraphics.UI.Writing.Markdown
{
    /// <summary>Shows the formats already while writing, but keeps their characters visible.</summary>
    public class MarkdownLanguage : ITextLanguage
    {
        private static readonly double[] headingScales = [1.6, 1.35, 1.15, 1.05, 1, 1];
        private static readonly TextFormat marker = new(TextColor.Dim);
        private static readonly TextFormat itemMarker = new(TextColor.Accent, IsBold: true);
        private static readonly TextFormat code = new(TextColor.Text, IsCode: true);

        public IReadOnlyDictionary<char, string> Enclosings { get; } = new Dictionary<char, string> { ['B'] = "**", ['I'] = "*" };

        // The state is 0, or the kind and number of the characters that began a block of code
        public int Highlight(string line, int state, List<TextSpan> spans)
        {
            if (state != 0)
            {
                var isEnd = MarkdownLine.IsClosingFence(line, new string(state > 0 ? '`' : '~', int.Abs(state)));
                spans.Add(new TextSpan(0, line.Length, isEnd ? marker : code));
                return isEnd ? 0 : state;
            }
            if (MarkdownLine.Fence().Match(line) is { Success: true } fence)
            {
                spans.Add(new TextSpan(0, line.Length, marker));
                return fence.Groups[1].Value[0] == '`' ? fence.Groups[1].Length : -fence.Groups[1].Length;
            }
            if (MarkdownLine.Divider().IsMatch(line))
            {
                spans.Add(new TextSpan(0, line.Length, marker));
                return 0;
            }

            var start = 0;
            while (MarkdownLine.Quote().Match(line[start..]) is { Success: true } quote)
            {
                spans.Add(new TextSpan(start, quote.Length, itemMarker));
                start += quote.Length;
            }

            var format = new TextFormat();
            if (MarkdownLine.Heading().Match(line[start..]) is { Success: true } heading)
            {
                format = new TextFormat(IsBold: true, Scale: headingScales[heading.Groups[1].Length - 1]);
                spans.Add(new TextSpan(start, heading.Length, format with { Color = TextColor.Dim }));
                start += heading.Length;
            }
            else if (MarkdownLine.Item().Match(line[start..]) is { Success: true } item)
            {
                spans.Add(new TextSpan(start, item.Length, itemMarker));
                start += item.Length;
            }

            foreach (var part in MarkdownInlines.Read(line, start))
            {
                var isLink = part.Style.HasFlag(MarkdownStyle.Link);
                spans.Add(new TextSpan(part.Start, part.Length, format with
                {
                    Color = part.IsMarker ? TextColor.Dim : part.Style.HasFlag(MarkdownStyle.Code) ? TextColor.Text : isLink ? TextColor.Accent : TextColor.Normal,
                    IsBold = format.IsBold || part.Style.HasFlag(MarkdownStyle.Bold),
                    IsItalic = part.Style.HasFlag(MarkdownStyle.Italic),
                    IsStruck = part.Style.HasFlag(MarkdownStyle.Struck) && !part.IsMarker,
                    IsCode = part.Style.HasFlag(MarkdownStyle.Code),
                }));
            }
            return 0;
        }

        // Lists and quotes go on in the next line
        public LineContinuation Continue(string line)
        {
            if (MarkdownLine.Divider().IsMatch(line)) return new("");

            if (MarkdownLine.Item().Match(line) is { Success: true } item)
            {
                var symbol = item.Groups[2].Value;
                if (int.TryParse(symbol[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var number)) symbol = $"{number + 1}{symbol[^1]}";
                var space = item.Groups[3].Length > 0 ? item.Groups[3].Value : " ";
                return new(item.Groups[1].Value + symbol + space + (item.Groups[4].Length > 0 ? "[ ] " : ""), item.Length == line.Length);
            }
            if (MarkdownLine.Quote().Match(line) is { Success: true } quote) return new("> ", quote.Length == line.Length);

            var indentation = 0;
            while (indentation < line.Length && char.IsWhiteSpace(line[indentation])) indentation++;
            return new(line[..indentation]);
        }
    }
}
