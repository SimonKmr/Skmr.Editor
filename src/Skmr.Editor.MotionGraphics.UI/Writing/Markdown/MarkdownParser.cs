using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Skmr.Editor.MotionGraphics.UI.Writing.Markdown
{
    /// <summary>
    /// Reads the blocks of a Markdown text: headings, paragraphs, lists, tasks, quotes, code and dividers.
    /// Everything else, such as tables, remains a paragraph.
    /// </summary>
    public static class MarkdownParser
    {
        private const int MaximumDepth = 16;

        public static IReadOnlyList<MarkdownBlock> Read(IReadOnlyList<string> lines) => Read(lines, 0);

        private static List<MarkdownBlock> Read(IReadOnlyList<string> lines, int depth)
        {
            var blocks = new List<MarkdownBlock>();
            for (int i = 0; i < lines.Count;)
            {
                if (string.IsNullOrWhiteSpace(lines[i]))
                {
                    i++;
                    continue;
                }
                var start = i;
                var block = ReadBlock(lines, ref i, depth);
                blocks.Add(block with { Source = string.Join('\n', lines.Skip(start).Take(i - start)) });
            }
            return blocks;
        }

        private static MarkdownBlock ReadBlock(IReadOnlyList<string> lines, ref int index, int depth)
        {
            var line = lines[index];
            if (MarkdownLine.Fence().Match(line) is { Success: true } fence)
            {
                var start = ++index;
                while (index < lines.Count && !MarkdownLine.IsClosingFence(lines[index], fence.Groups[1].Value)) index++;
                var text = string.Join('\n', lines.Skip(start).Take(index - start));
                index = Math.Min(index + 1, lines.Count);
                return new MarkdownCode(fence.Groups[2].Value.Trim(), text);
            }
            if (MarkdownLine.Heading().Match(line) is { Success: true } heading)
            {
                index++;
                return new MarkdownHeading(heading.Groups[1].Length, line[heading.Length..].Trim());
            }
            if (MarkdownLine.Divider().IsMatch(line))
            {
                index++;
                return new MarkdownDivider();
            }
            if (depth < MaximumDepth)
            {
                if (MarkdownLine.Quote().IsMatch(line)) return ReadQuote(lines, ref index, depth);
                if (MarkdownLine.Item().Match(line) is { Success: true } item) return ReadList(lines, ref index, item.Groups[2].Value, depth);
            }
            return ReadParagraph(lines, ref index);
        }

        private static MarkdownQuote ReadQuote(IReadOnlyList<string> lines, ref int index, int depth)
        {
            var content = new List<string>();
            while (index < lines.Count && MarkdownLine.Quote().Match(lines[index]) is { Success: true } quote) content.Add(lines[index++][quote.Length..]);
            return new MarkdownQuote(Read(content, depth + 1));
        }

        private static MarkdownList ReadList(IReadOnlyList<string> lines, ref int index, string firstMarker, int depth)
        {
            var isNumbered = char.IsAsciiDigit(firstMarker[0]);
            var items = new List<MarkdownItem>();
            var indentation = GetIndentation(lines[index]);
            while (index < lines.Count && MarkdownLine.Item().Match(lines[index]) is { Success: true } item)
            {
                // Less indented lines belong to an outer list. Changing between numbers and points begins a new one.
                if (GetIndentation(lines[index]) < indentation || char.IsAsciiDigit(item.Groups[2].Value[0]) != isNumbered || MarkdownLine.Divider().IsMatch(lines[index])) break;

                var content = new List<string> { lines[index++][item.Length..] };
                while (index < lines.Count)
                {
                    var line = lines[index];
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        // Only belongs to the item if it goes on afterwards
                        if (index + 1 >= lines.Count || string.IsNullOrWhiteSpace(lines[index + 1]) || GetIndentation(lines[index + 1]) <= indentation) break;
                        content.Add("");
                    }
                    else if (GetIndentation(line) > indentation)
                    {
                        content.Add(RemoveIndentation(line, indentation + 2));
                    }
                    else if (content[^1].Length > 0 && !BeginsBlock(line))
                    {
                        content.Add(line);
                    }
                    else
                    {
                        break;
                    }
                    index++;
                }

                bool? isDone = item.Groups[4].Length > 0 ? item.Groups[4].Value[1] != ' ' : null;
                items.Add(new MarkdownItem(isDone, Read(content, depth + 1)));

                // Empty lines between items
                var next = index;
                while (next < lines.Count && string.IsNullOrWhiteSpace(lines[next])) next++;
                if (next < lines.Count && MarkdownLine.Item().IsMatch(lines[next])) index = next;
            }
            int? firstNumber = isNumbered ? int.Parse(firstMarker[..^1], CultureInfo.InvariantCulture) : null;
            return new MarkdownList(firstNumber, items);
        }

        private static MarkdownParagraph ReadParagraph(IReadOnlyList<string> lines, ref int index)
        {
            var text = new StringBuilder();
            var first = index;
            while (index < lines.Count && !string.IsNullOrWhiteSpace(lines[index]) && (index == first || !BeginsBlock(lines[index])))
            {
                var line = lines[index++];
                // Two spaces at the end demand a new line
                text.Append(line.Trim()).Append(line.EndsWith("  ") ? '\n' : ' ');
            }
            return new MarkdownParagraph(text.ToString().Trim());
        }

        private static bool BeginsBlock(string line) => MarkdownLine.Fence().IsMatch(line) || MarkdownLine.Heading().IsMatch(line)
            || MarkdownLine.Divider().IsMatch(line) || MarkdownLine.Quote().IsMatch(line) || MarkdownLine.Item().IsMatch(line);

        private static int GetIndentation(string line)
        {
            var width = 0;
            foreach (var c in line)
            {
                if (c == ' ') width++;
                else if (c == '\t') width += 4;
                else break;
            }
            return width;
        }

        private static string RemoveIndentation(string line, int width)
        {
            var index = 0;
            for (int removed = 0; index < line.Length && removed < width && line[index] is ' ' or '\t'; index++) removed += line[index] == ' ' ? 1 : 4;
            return line[index..];
        }
    }
}
