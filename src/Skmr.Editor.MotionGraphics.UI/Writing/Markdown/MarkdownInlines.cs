using System;
using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Writing.Markdown
{
    [Flags]
    public enum MarkdownStyle { None = 0, Bold = 1, Italic = 2, Struck = 4, Code = 8, Link = 16 }

    /// <param name="IsMarker">Only written to describe the format, for example **</param>
    public readonly record struct MarkdownPart(int Start, int Length, MarkdownStyle Style, bool IsMarker);

    /// <summary>
    /// Formats within a paragraph. The parts cover the complete text, so that the editor can show all of them
    /// and the view only those that are no markers.
    /// </summary>
    public static class MarkdownInlines
    {
        private const int MaximumDepth = 16;

        public static List<MarkdownPart> Read(string text, int start = 0)
        {
            var parts = new List<MarkdownPart>();
            Read(text, start, text.Length, MarkdownStyle.None, 0, parts);
            return parts;
        }

        private static void Read(string text, int start, int end, MarkdownStyle style, int depth, List<MarkdownPart> parts)
        {
            var plain = start;
            var index = start;

            void Add(int from, int to, MarkdownStyle partStyle, bool isMarker)
            {
                if (to > from) parts.Add(new MarkdownPart(from, to - from, partStyle, isMarker));
            }

            // Text between two markers, which can contain further formats
            void AddEnclosed(int contentStart, int contentEnd, int after, MarkdownStyle added)
            {
                Add(plain, index, style, false);
                Add(index, contentStart, style | added, true);
                if (added == MarkdownStyle.Code || depth >= MaximumDepth) Add(contentStart, contentEnd, style | added, false);
                else Read(text, contentStart, contentEnd, style | added, depth + 1, parts);
                Add(contentEnd, after, style | added, true);
                plain = index = after;
            }

            while (index < end)
            {
                var c = text[index];
                if (c == '\\' && index + 1 < end && char.IsPunctuation(text[index + 1]) | char.IsSymbol(text[index + 1]))
                {
                    Add(plain, index, style, false);
                    Add(index, index + 1, style, true);
                    plain = index + 1;
                    index += 2;
                }
                else if (c == '`')
                {
                    var length = GetRunLength(text, index, end);
                    var close = FindCode(text, index + length, end, length);
                    if (close < 0) index += length;
                    else AddEnclosed(index + length, close, close + length, MarkdownStyle.Code);
                }
                else if (c is '*' or '_' or '~')
                {
                    var length = GetRunLength(text, index, end);
                    var close = GetStyle(c, length) is not MarkdownStyle.None && CanOpen(text, index, length, end) ? FindClosing(text, index + length, end, c, length) : -1;
                    if (close < 0) index += length;
                    else AddEnclosed(index + length, close, close + length, GetStyle(c, length));
                }
                else if (c == '[' && FindLink(text, index, end) is var (labelEnd, after))
                {
                    AddEnclosed(index + 1, labelEnd, after, MarkdownStyle.Link);
                }
                else
                {
                    index++;
                }
            }
            Add(plain, end, style, false);
        }

        private static MarkdownStyle GetStyle(char c, int length) => (c, length) switch
        {
            ('~', 2) => MarkdownStyle.Struck,
            ('~', _) => MarkdownStyle.None,
            (_, 1) => MarkdownStyle.Italic,
            (_, 2) => MarkdownStyle.Bold,
            (_, 3) => MarkdownStyle.Bold | MarkdownStyle.Italic,
            _ => MarkdownStyle.None,
        };

        private static int GetRunLength(string text, int start, int end)
        {
            var index = start;
            while (index < end && text[index] == text[start]) index++;
            return index - start;
        }

        // A star with spaces around it is multiplication, and names like some_long_name contain no italic text
        private static bool CanOpen(string text, int start, int length, int end)
            => start + length < end && !char.IsWhiteSpace(text[start + length]) && !(text[start] == '_' && start > 0 && char.IsLetterOrDigit(text[start - 1]));

        private static bool CanClose(string text, int start, int length, int end)
            => !char.IsWhiteSpace(text[start - 1]) && !(text[start] == '_' && start + length < end && char.IsLetterOrDigit(text[start + length]));

        private static int FindClosing(string text, int start, int end, char c, int length)
        {
            for (int i = start; i < end;)
            {
                if (text[i] == '\\')
                {
                    i += 2;
                }
                else if (text[i] == '`')
                {
                    var run = GetRunLength(text, i, end);
                    var close = FindCode(text, i + run, end, run);
                    i = close < 0 ? i + run : close + run;
                }
                else if (text[i] == c)
                {
                    var run = GetRunLength(text, i, end);
                    if (run == length && i > start && CanClose(text, i, length, end)) return i;
                    // Such as **bold and *italic***, the inner format ends first
                    if (run == 3 && length < 3 && i > start && CanClose(text, i, run, end)) return i + run - length;
                    i += run;
                }
                else
                {
                    i++;
                }
            }
            return -1;
        }

        private static int FindCode(string text, int start, int end, int length)
        {
            for (int i = start; i < end;)
            {
                if (text[i] != '`')
                {
                    i++;
                    continue;
                }
                var run = GetRunLength(text, i, end);
                if (run == length) return i;
                i += run;
            }
            return -1;
        }

        private static (int LabelEnd, int After)? FindLink(string text, int start, int end)
        {
            var close = text.IndexOf(']', start, end - start);
            if (close <= start + 1 || close + 1 >= end || text[close + 1] != '(') return null;
            var after = text.IndexOf(')', close, end - close);
            return after < 0 ? null : (close, after + 1);
        }
    }
}
