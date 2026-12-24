using Avalonia;
using Avalonia.Media.TextFormatting;
using Skmr.Editor.MotionGraphics.UI.Writing;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Views.Writing
{
    /// <summary>
    /// The displayed lines of a document. A line is only formatted when it becomes visible, until then its height is
    /// estimated, so that long texts open immediately.
    /// </summary>
    internal sealed class TextLines : IDisposable
    {
        private sealed class Line
        {
            /// <summary>State of the language at its beginning and end, see <see cref="ITextLanguage"/></summary>
            public int StartState, EndState;
            public List<TextSpan> Spans = [];
            public TextLayout? Layout;

            /// <summary>0 if it is unknown</summary>
            public double Height;

            public void Reset()
            {
                Layout?.Dispose();
                Layout = null;
                Height = 0;
            }
        }

        private readonly TextDocument document;
        private readonly ITextLanguage language;
        private readonly TextTheme theme;
        private readonly List<Line> lines = [];

        // Upper end of every line and the end of the last one
        private double[] tops = [];
        private bool areTopsValid;
        private double width = 1;

        public double Height => GetTops()[lines.Count];

        /// <summary>Lines are wrapped at this width.</summary>
        public double Width
        {
            get => width;
            set
            {
                if (value == width) return;
                width = value;
                foreach (var line in lines) line.Reset();
                areTopsValid = false;
            }
        }

        public TextLines(TextDocument document, ITextLanguage language, TextTheme theme)
        {
            this.document = document;
            this.language = language;
            this.theme = theme;
            document.Changed += OnChanged;
            OnChanged(new TextChange(0, 0, document.Lines.Count));
        }

        public void Dispose()
        {
            document.Changed -= OnChanged;
            foreach (var line in lines) line.Reset();
        }

        private void OnChanged(TextChange change)
        {
            for (int i = 0; i < change.RemovedLines; i++) lines[change.Line + i].Reset();
            lines.RemoveRange(change.Line, change.RemovedLines);
            var added = new Line[change.AddedLines];
            for (int i = 0; i < added.Length; i++) added[i] = new Line();
            lines.InsertRange(change.Line, added);
            areTopsValid = false;

            // The lines after the change only have to be read again if something longer begins or ends there
            var state = change.Line > 0 ? lines[change.Line - 1].EndState : 0;
            for (int i = change.Line; i < lines.Count; i++)
            {
                var line = lines[i];
                if (i >= change.Line + change.AddedLines && line.StartState == state) break;
                line.Reset();
                line.Spans.Clear();
                line.StartState = state;
                line.EndState = state = language.Highlight(document.Lines[i], state, line.Spans);
            }
        }

        public TextLayout GetLayout(int index)
        {
            var line = lines[index];
            if (line.Layout is not null) return line.Layout;

            line.Layout = theme.CreateLayout(document.Lines[index], line.Spans, width);
            if (line.Height != line.Layout.Height)
            {
                line.Height = line.Layout.Height;
                areTopsValid = false;
            }
            return line.Layout;
        }

        public double GetTop(int index) => GetTops()[index];

        /// <returns>The closest line</returns>
        public int GetIndex(double y)
        {
            var index = Array.BinarySearch(GetTops(), 0, lines.Count, y);
            return Math.Clamp(index < 0 ? ~index - 1 : index, 0, lines.Count - 1);
        }

        private double[] GetTops()
        {
            if (areTopsValid) return tops;
            if (tops.Length != lines.Count + 1) tops = new double[lines.Count + 1];
            var top = 0.0;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (line.Height == 0)
                {
                    var length = document.Lines[i].Length * theme.FontSize * 0.5;
                    line.Height = theme.GetLineHeight(line.Spans) * Math.Max(1, Math.Ceiling(length / width));
                }
                tops[i] = top;
                top += line.Height;
            }
            tops[lines.Count] = top;
            areTopsValid = true;
            return tops;
        }

        /// <returns>The place of the caret</returns>
        public Rect GetCaret(TextPosition position)
        {
            var caret = GetLayout(position.Line).HitTestTextPosition(position.Column);
            return new Rect(caret.X, GetTop(position.Line) + caret.Y, 1, caret.Height);
        }

        /// <returns>The position that is closest to the point</returns>
        public TextPosition GetPosition(Point point)
        {
            var index = GetIndex(point.Y);
            var (row, y) = GetRow(index, point.Y);
            var hit = row.GetCharacterHitFromDistance(point.X);
            return new TextPosition(index, Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, row.FirstTextSourceIndex, GetRowEnd(index, row)));
        }

        /// <returns>Beginning and end of the displayed row, which is only a part of the line if it is wrapped</returns>
        public (TextPosition Start, TextPosition End) GetRow(TextPosition position)
        {
            var caret = GetCaret(position);
            var (row, _) = GetRow(position.Line, caret.Center.Y);
            return (position with { Column = row.FirstTextSourceIndex }, position with { Column = GetRowEnd(position.Line, row) });
        }

        private (TextLine Row, double Top) GetRow(int index, double y)
        {
            var rows = GetLayout(index).TextLines;
            var top = GetTop(index);
            for (int i = 0; ; i++)
            {
                if (i == rows.Count - 1 || y < top + rows[i].Height) return (rows[i], top);
                top += rows[i].Height;
            }
        }

        // The position after the last character of a wrapped row is already displayed in the next one
        private int GetRowEnd(int index, TextLine row)
        {
            var length = document.Lines[index].Length;
            var end = Math.Min(row.FirstTextSourceIndex + row.Length, length);
            return end == length ? end : Math.Max(row.FirstTextSourceIndex, end - 1);
        }
    }
}
