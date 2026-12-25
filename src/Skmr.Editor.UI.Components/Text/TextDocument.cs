using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Skmr.Editor.UI.Components.Text
{
    /// <summary>Complete lines were replaced by others.</summary>
    /// <param name="Line">The first one that changed</param>
    public record TextChange(int Line, int RemovedLines, int AddedLines);

    /// <summary>A text that can be edited, with its own undo steps. It knows nothing about how it is displayed.</summary>
    public class TextDocument
    {
        private record Edit(TextPosition Start, string Removed, string Added);

        private readonly List<string> lines = [""];
        private readonly Stack<List<Edit>> undoSteps = [];
        private readonly Stack<List<Edit>> redoSteps = [];
        private bool isTyping;
        private bool isUpdating;
        private int groups;

        /// <summary>There is always at least one, without the characters that separate them</summary>
        public IReadOnlyList<string> Lines => lines;

        public TextPosition End => new(lines.Count - 1, lines[^1].Length);
        public bool CanUndo => undoSteps.Count > 0;
        public bool CanRedo => redoSteps.Count > 0;

        public event Action<TextChange>? Changed;

        /// <summary>Lines are separated by \n. Setting another text removes the undo steps.</summary>
        public string Text
        {
            get => string.Join('\n', lines);
            set
            {
                undoSteps.Clear();
                redoSteps.Clear();
                isTyping = isUpdating = false;
                Apply(new TextRange(default, End), Normalize(value));
            }
        }

        /// <summary>
        /// Takes over a text that was changed somewhere else. Only the different part is replaced, so that everything else stays where it is.
        /// Several changes of the same number or word, for example by a slider, become one undo step.
        /// </summary>
        public void Update(string text)
        {
            var (old, updated) = (Text, Normalize(text));
            if (old == updated) return;
            int start = 0, end = 0;
            while (start < Math.Min(old.Length, updated.Length) && old[start] == updated[start]) start++;
            while (end < Math.Min(old.Length, updated.Length) - start && old[^(end + 1)] == updated[^(end + 1)]) end++;
            static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '.';
            while (start > 0 && IsWord(old[start - 1])) start--;
            while (end > 0 && IsWord(old[^end])) end--;

            var range = new TextRange(GetEnd(default, old[..start]), GetEnd(default, old[..^end]));
            var edit = new Edit(range.Start, old[start..^end], updated[start..^end]);
            if (isUpdating && undoSteps.TryPeek(out var step) && step[^1] is var last && last.Start == edit.Start && last.Added == edit.Removed) step[^1] = last with { Added = edit.Added };
            else undoSteps.Push([edit]);
            redoSteps.Clear();
            (isTyping, isUpdating) = (false, true);
            Apply(range, edit.Added);
        }

        public string GetText(TextRange range)
        {
            var (start, end) = (range.Start, range.End);
            if (start.Line == end.Line) return lines[start.Line][start.Column..end.Column];

            var result = new StringBuilder(lines[start.Line], start.Column, lines[start.Line].Length - start.Column, 64);
            for (int i = start.Line + 1; i < end.Line; i++) result.Append('\n').Append(lines[i]);
            return result.Append('\n').Append(lines[end.Line], 0, end.Column).ToString();
        }

        /// <returns>The closest position that exists</returns>
        public TextPosition Clamp(TextPosition position)
        {
            if (position.Line < 0) return default;
            if (position.Line >= lines.Count) return End;
            return position with { Column = Math.Clamp(position.Column, 0, lines[position.Line].Length) };
        }

        /// <param name="isTyping">Single characters one after another become one undo step for each word</param>
        /// <returns>The end of the new text</returns>
        public TextPosition Replace(TextRange range, string text, bool isTyping = false)
        {
            text = Normalize(text);
            var removed = GetText(range);
            if (removed == text) return range.End;

            var edit = new Edit(range.Start, removed, text);
            if (isTyping && this.isTyping && groups == 0 && undoSteps.TryPeek(out var step) && Combine(step[^1], edit) is Edit combined) step[^1] = combined;
            else if (groups > 0 && undoSteps.TryPeek(out var group)) group.Add(edit);
            else undoSteps.Push([edit]);
            this.isTyping = isTyping;
            isUpdating = false;
            redoSteps.Clear();
            return Apply(range, text);
        }

        /// <summary>All changes until the result is disposed become a single undo step.</summary>
        public IDisposable BeginGroup()
        {
            if (groups++ == 0) undoSteps.Push([]);
            return new Group(this);
        }

        private sealed class Group(TextDocument document) : IDisposable
        {
            public void Dispose()
            {
                if (--document.groups > 0) return;
                document.isTyping = false;
                if (document.undoSteps.Peek().Count == 0) document.undoSteps.Pop();
            }
        }

        /// <summary>The next typed character begins a new undo step, for example because the caret was moved.</summary>
        public void EndTyping() => isTyping = isUpdating = false;

        /// <returns>Where the text changed, null if there is nothing to undo</returns>
        public TextPosition? Undo()
        {
            if (!undoSteps.TryPop(out var step)) return null;
            EndTyping();
            redoSteps.Push(step);
            TextPosition result = default;
            foreach (var edit in Enumerable.Reverse(step)) result = Apply(new TextRange(edit.Start, GetEnd(edit.Start, edit.Added)), edit.Removed);
            return result;
        }

        /// <returns>Where the text changed, null if there is nothing to redo</returns>
        public TextPosition? Redo()
        {
            if (!redoSteps.TryPop(out var step)) return null;
            EndTyping();
            undoSteps.Push(step);
            TextPosition result = default;
            foreach (var edit in step) result = Apply(new TextRange(edit.Start, GetEnd(edit.Start, edit.Removed)), edit.Added);
            return result;
        }

        private static Edit? Combine(Edit last, Edit next)
        {
            // Backspace
            if (last.Added == "" && next.Added == "" && GetEnd(next.Start, next.Removed) == last.Start) return new Edit(next.Start, next.Removed + last.Removed, "");

            if (next.Removed != "" || last.Added == "" || next.Added.Contains('\n') || GetEnd(last.Start, last.Added) != next.Start) return null;
            var beginsWord = char.IsWhiteSpace(last.Added[^1]) && !char.IsWhiteSpace(next.Added[0]);
            return beginsWord ? null : last with { Added = last.Added + next.Added };
        }

        private TextPosition Apply(TextRange range, string text)
        {
            var (start, end) = (range.Start, range.End);
            var added = (lines[start.Line][..start.Column] + text + lines[end.Line][end.Column..]).Split('\n');
            var removed = end.Line - start.Line + 1;
            if (removed == 1 && added.Length == 1)
            {
                lines[start.Line] = added[0];
            }
            else
            {
                lines.RemoveRange(start.Line, removed);
                lines.InsertRange(start.Line, added);
            }
            Changed?.Invoke(new TextChange(start.Line, removed, added.Length));
            return GetEnd(start, text);
        }

        private static TextPosition GetEnd(TextPosition start, string text)
        {
            var last = text.LastIndexOf('\n');
            return last < 0 ? start with { Column = start.Column + text.Length } : new TextPosition(start.Line + text.Count(x => x == '\n'), text.Length - last - 1);
        }

        private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
    }
}
