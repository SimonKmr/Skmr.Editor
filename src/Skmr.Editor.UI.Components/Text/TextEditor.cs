using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TextRange = Skmr.Editor.UI.Components.Text.TextRange;

namespace Skmr.Editor.UI.Components.Text
{
    /// <summary>
    /// An editor for text and code. What the text means is described by an <see cref="ITextLanguage"/>, how it looks
    /// by a <see cref="TextTheme"/>. Long lines are wrapped.
    /// </summary>
    public class TextEditor : Control
    {
        private const double Padding = 16;
        private static readonly IBrush caretLine = Palette.WithAlpha(12);
        private const string Indentation = "    ";

        private readonly DispatcherTimer blinking = new() { Interval = TimeSpan.FromMilliseconds(530) };
        private readonly ScrollViewer scroll;
        private ITextLanguage language;
        private TextTheme theme;
        private TextLines lines;

        // The other end of the selection
        private TextPosition anchor;
        private TextPosition caret;

        // Up and down try to stay at the same place, also after shorter lines
        private double? preferredX;
        private bool isCaretShown = true;
        private bool isSelecting;
        private bool isScrollPending;

        // Only contains the list, everything else is drawn
        private readonly Panel view = new();
        private readonly CompletionList completions;
        private IReadOnlyList<TextMark> marks = [];
        private IReadOnlyList<TextNote> notes = [];
        private string? markMessage;

        /// <summary>Contains the editor, add it to the window instead of the editor itself.</summary>
        public Control View => view;

        public TextDocument Document { get; } = new();

        /// <summary>Numbers of the lines at the left side</summary>
        public bool HasLineNumbers { get; init; }

        /// <summary>Longer lines are difficult to read, the text is centered if there is more space.</summary>
        public double MaximumTextWidth { get; init; } = double.PositiveInfinity;

        /// <summary>Shown as long as there is no text</summary>
        public string Hint { get; init; } = "";

        public bool HighlightsCaretLine { get; init; }

        /// <summary>What can be written at a position, null if this is not supported. It is asked again after every typed character.</summary>
        public Func<TextPosition, TextCompletions>? Complete { get; init; }

        /// <summary>They belong to the current text and have to be set again after a change.</summary>
        public IReadOnlyList<TextMark> Marks
        {
            get => marks;
            set
            {
                marks = value;
                InvalidateVisual();
            }
        }

        /// <summary>Like <see cref="Marks"/></summary>
        public IReadOnlyList<TextNote> Notes
        {
            get => notes;
            set
            {
                notes = value;
                InvalidateVisual();
            }
        }

        public TextPosition Caret => caret;
        public TextRange Selection => TextRange.Between(anchor, caret);

        public ITextLanguage Language
        {
            get => language;
            set
            {
                language = value;
                Reset();
            }
        }

        public TextTheme TextTheme
        {
            get => theme;
            set
            {
                theme = value;
                Reset();
            }
        }

        public TextEditor(ITextLanguage language, TextTheme theme)
        {
            this.language = language;
            this.theme = theme;
            lines = new TextLines(Document, language, theme);

            Focusable = true;
            Cursor = new Cursor(StandardCursorType.Ibeam);
            scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = this };
            scroll.ScrollChanged += (_, e) =>
            {
                InvalidateVisual();
                if (e.OffsetDelta != default) completions!.Hide();
            };
            view.Children.Add(scroll);
            completions = new CompletionList(this, view);
            completions.Chosen += Apply;
            Document.Changed += _ =>
            {
                caret = Document.Clamp(caret);
                anchor = Document.Clamp(anchor);
                // It belongs to the old text, writing shows it again
                completions!.Hide();
                InvalidateMeasure();
                InvalidateVisual();
            };
            blinking.Tick += (_, _) =>
            {
                isCaretShown = !isCaretShown;
                InvalidateVisual();
            };
            ContextMenu = CreateMenu();
        }

        private void Reset()
        {
            lines.Dispose();
            lines = new TextLines(Document, language, theme);
            InvalidateMeasure();
            InvalidateVisual();
        }

        #region Drawing

        private double GetNumbersWidth() => HasLineNumbers ? Math.Max(3, Document.Lines.Count.ToString(CultureInfo.InvariantCulture).Length) * theme.FontSize * 0.65 + 12 : 0;

        private Point GetOrigin()
        {
            var numbers = GetNumbersWidth();
            return new Point(numbers + Math.Max(Padding, Math.Round((Bounds.Width - numbers - lines.Width) / 2)), Padding);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 800;
            lines.Width = Math.Clamp(width - GetNumbersWidth() - 2 * Padding, 50, Math.Max(50, MaximumTextWidth));
            FormatVisibleLines();
            // The last line can be scrolled away from the lower end
            return new Size(width, lines.Height + 2 * Padding + scroll.Viewport.Height / 3);
        }

        protected override Size ArrangeOverride(Size finalSize) => finalSize;

        /// <returns>First and last visible line</returns>
        private (int First, int Last) FormatVisibleLines()
        {
            var top = scroll.Offset.Y - Padding;
            var first = lines.GetIndex(top);
            var last = first;
            for (; last < Document.Lines.Count; last++)
            {
                lines.GetLayout(last);
                if (lines.GetTop(last) > top + scroll.Viewport.Height) break;
            }
            return (first, Math.Min(last, Document.Lines.Count - 1));
        }

        public override void Render(DrawingContext context)
        {
            // Also makes the empty space clickable
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

            var height = lines.Height;
            var (first, last) = FormatVisibleLines();
            // The estimated height was wrong
            if (lines.Height != height) Dispatcher.UIThread.Post(InvalidateMeasure);

            var origin = GetOrigin();
            var selection = Selection;
            for (int i = first; i <= last; i++)
            {
                var layout = lines.GetLayout(i);
                var position = origin + new Point(0, lines.GetTop(i));
                if (HighlightsCaretLine && IsFocused && i == caret.Line) context.FillRectangle(caretLine, new Rect(0, position.Y, Bounds.Width, layout.Height));
                if (!selection.IsEmpty && i >= selection.Start.Line && i <= selection.End.Line) DrawSelection(context, i, layout, position, selection);
                layout.Draw(context, position);
                if (HasLineNumbers) DrawNumber(context, i, layout, position.Y);
                foreach (var mark in marks.Where(x => x.Range.Start.Line == i)) DrawMark(context, mark, layout, position);
            }
            foreach (var note in notes) DrawNote(context, note, first, last, origin);

            if (Hint.Length > 0 && Document.End == default)
            {
                using var hint = theme.CreateLayout(Hint, [new TextSpan(0, Hint.Length, new TextFormat(TextColor.Dim))], lines.Width);
                hint.Draw(context, origin);
            }
            if (IsFocused && isCaretShown)
            {
                var place = lines.GetCaret(caret);
                context.FillRectangle(Palette.Accent, new Rect(origin.X + place.X - 1, origin.Y + place.Y + 2, 2, place.Height - 4));
            }
        }

        private void DrawSelection(DrawingContext context, int index, TextLayout layout, Point position, TextRange selection)
        {
            var start = index == selection.Start.Line ? selection.Start.Column : 0;
            var end = index == selection.End.Line ? selection.End.Column : Document.Lines[index].Length;
            foreach (var part in layout.HitTestTextRange(start, end - start)) context.FillRectangle(Palette.Selected, part.Translate(position));

            // The end of the line is selected as well
            if (index == selection.End.Line) return;
            var place = layout.HitTestTextPosition(end);
            context.FillRectangle(Palette.Selected, new Rect(position.X + place.X, position.Y + place.Y, 6, place.Height));
        }

        private void DrawNumber(DrawingContext context, int index, TextLayout layout, double y)
        {
            var number = new FormattedText((index + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Text.TextTheme.CodeFont), theme.FontSize * 0.85, index == caret.Line ? Palette.Text : Palette.DimText);
            var row = layout.TextLines[0];
            context.DrawText(number, new Point(GetNumbersWidth() - number.Width, y + (row.Height - number.Height) / 2));
        }

        // The document can already be shorter than the range
        private static IReadOnlyList<Rect> GetParts(TextMark mark, TextLayout layout, int length)
        {
            var start = Math.Min(mark.Range.Start.Column, length);
            var end = mark.Range.End.Line > mark.Range.Start.Line ? length : Math.Min(mark.Range.End.Column, length);
            if (end > start) return [.. layout.HitTestTextRange(start, end - start)];
            // Something is missing after the last character
            var place = layout.HitTestTextPosition(start);
            return [new Rect(place.X, place.Y, 7, place.Height)];
        }

        private void DrawMark(DrawingContext context, TextMark mark, TextLayout layout, Point position)
        {
            foreach (var part in GetParts(mark, layout, Document.Lines[mark.Range.Start.Line].Length))
            {
                var y = position.Y + part.Bottom - 3;
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    g.BeginFigure(new Point(position.X + part.X, y), false);
                    for (int i = 1; i * 2 <= Math.Max(6, part.Width); i++) g.LineTo(new Point(position.X + part.X + i * 2, y + (i % 2 == 0 ? 0 : 2)));
                    g.EndFigure(false);
                }
                context.DrawGeometry(null, new Pen(Palette.Error), geometry);
            }
        }

        private void DrawNote(DrawingContext context, TextNote note, int first, int last, Point origin)
        {
            var end = Math.Min(note.Line + note.Rows, Document.Lines.Count);
            if (note.Line < 0 || note.Line >= Document.Lines.Count || end <= first || note.Line > last) return;
            var left = Bounds.Width - Padding - note.Width;
            var bottom = 0.0;
            for (int i = note.Line; i < end; i++)
            {
                var layout = lines.GetLayout(i);
                if (origin.X + layout.WidthIncludingTrailingWhitespace + Padding > left)
                {
                    if (i == note.Line) return;
                    break;
                }
                bottom = origin.Y + lines.GetTop(i) + layout.Height;
            }
            var area = new Rect(left, origin.Y + lines.GetTop(note.Line), note.Width, 0);
            area = area.WithHeight(bottom - area.Y);
            using var clip = context.PushClip(area);
            note.Draw(context, area);
        }

        private void UpdateToolTip(Point point)
        {
            var origin = GetOrigin();
            var index = lines.GetIndex(point.Y - origin.Y);
            var position = origin + new Point(0, lines.GetTop(index));
            var mark = marks.FirstOrDefault(x => x.Range.Start.Line == index
                && GetParts(x, lines.GetLayout(index), Document.Lines[index].Length).Any(y => y.Translate(position).Contains(point)));
            if (mark?.Message == markMessage) return;
            markMessage = mark?.Message;
            ToolTip.SetIsOpen(this, false);
            ToolTip.SetTip(this, markMessage);
        }

        #endregion

        #region Completions

        /// <param name="isTyping">Not as long as nothing of a name was written</param>
        private void ShowCompletions(bool isTyping)
        {
            if (Complete is null || !Selection.IsEmpty)
            {
                completions.Hide();
                return;
            }
            var result = Complete(caret);
            var typed = Document.GetText(new TextRange(result.Range.Start, caret));
            // Enter means a new line then, also if there are longer names
            var isComplete = isTyping && result.Items.Any(x => x.Text == Document.GetText(result.Range));
            if (result.Items.Count == 0 || isComplete || isTyping && typed.Length == 0)
            {
                completions.Hide();
                return;
            }
            var place = lines.GetCaret(result.Range.Start);
            completions.Show(result, place.Translate(GetOrigin()));
        }

        private void Apply(TextCompletion completion)
        {
            if (completions.Shown is not { } shown) return;
            completions.Hide();
            preferredX = null;
            Document.EndTyping();
            var end = Document.Replace(shown.Range, completion.Text);
            SetCaret(end, false);
            var index = completion.Argument is null ? -1 : completion.Text.LastIndexOf(completion.Argument, StringComparison.Ordinal);
            if (index < 0) return;
            var start = shown.Range.Start with { Column = shown.Range.Start.Column + index };
            SetCaret(start, false);
            SetCaret(start with { Column = start.Column + completion.Argument!.Length }, true);
        }

        private Action? GetCompletionCommand(Key key, bool isCommand)
        {
            if (isCommand && key == Key.Space && Complete is not null) return () => ShowCompletions(false);
            if (completions.Selected is not { } selected || isCommand) return null;
            return key switch
            {
                Key.Up => () => completions.Move(-1),
                Key.Down => () => completions.Move(1),
                Key.Enter or Key.Tab => () => Apply(selected),
                Key.Escape => completions.Hide,
                _ => null,
            };
        }

        #endregion

        #region Caret and selection

        /// <param name="isSelecting">The other end of the selection stays where it is</param>
        public void MoveTo(TextPosition position, bool isSelecting = false)
        {
            Document.EndTyping();
            preferredX = null;
            completions.Hide();
            SetCaret(Document.Clamp(position), isSelecting);
        }

        public void SelectAll()
        {
            MoveTo(default);
            SetCaret(Document.End, true);
        }

        private void SetCaret(TextPosition position, bool isSelecting)
        {
            caret = position;
            if (!isSelecting) anchor = position;
            RestartBlinking();
            InvalidateVisual();
            ScrollToCaret();
        }

        private void RestartBlinking()
        {
            isCaretShown = true;
            blinking.Stop();
            if (IsFocused) blinking.Start();
        }

        // Later, because the size of a changed text is not known yet
        private void ScrollToCaret()
        {
            if (isScrollPending) return;
            isScrollPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                isScrollPending = false;
                scroll.UpdateLayout();
                var place = lines.GetCaret(caret);
                var (top, bottom) = (place.Top, place.Bottom + 2 * Padding);
                var offset = Math.Max(bottom - scroll.Viewport.Height, Math.Min(scroll.Offset.Y, top));
                if (offset != scroll.Offset.Y) scroll.Offset = new Vector(0, offset);
            }, DispatcherPriority.Loaded);
        }

        private void MoveVertically(double distance, bool isSelecting)
        {
            var place = lines.GetCaret(caret);
            var x = preferredX ?? place.X;
            var y = (distance < 0 ? place.Top : place.Bottom) + distance;
            var target = y < 0 ? default : y > lines.Height ? Document.End : lines.GetPosition(new Point(x, y));
            MoveTo(target, isSelecting);
            preferredX = x;
        }

        private TextPosition GetNext(TextPosition position, bool isWord)
        {
            var line = Document.Lines[position.Line];
            if (position.Column == line.Length) return position.Line == Document.Lines.Count - 1 ? position : new TextPosition(position.Line + 1, 0);
            if (!isWord) return position with { Column = position.Column + StringInfo.GetNextTextElementLength(line, position.Column) };

            var column = position.Column;
            var kind = GetKind(line[column]);
            while (column < line.Length && GetKind(line[column]) == kind) column++;
            while (column < line.Length && char.IsWhiteSpace(line[column])) column++;
            return position with { Column = column };
        }

        private TextPosition GetPrevious(TextPosition position, bool isWord)
        {
            if (position.Column == 0) return position.Line == 0 ? position : new TextPosition(position.Line - 1, Document.Lines[position.Line - 1].Length);
            var line = Document.Lines[position.Line];
            var column = position.Column;
            if (!isWord)
            {
                // Characters such as emojis consist of several parts, which can only be read forwards
                var start = 0;
                while (start + StringInfo.GetNextTextElementLength(line, start) is var next && next < column) start = next;
                return position with { Column = start };
            }

            while (column > 0 && char.IsWhiteSpace(line[column - 1])) column--;
            if (column == 0) return position with { Column = 0 };
            var kind = GetKind(line[column - 1]);
            while (column > 0 && GetKind(line[column - 1]) == kind) column--;
            return position with { Column = column };
        }

        // Words end where the kind changes
        private static int GetKind(char c) => char.IsWhiteSpace(c) ? 0 : char.IsLetterOrDigit(c) || c == '_' || char.IsSurrogate(c) || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark ? 1 : 2;

        private void SelectWord(TextPosition position)
        {
            var line = Document.Lines[position.Line];
            if (line.Length == 0) return;
            var start = Math.Min(position.Column, line.Length - 1);
            var kind = GetKind(line[start]);
            var end = start;
            while (start > 0 && GetKind(line[start - 1]) == kind) start--;
            while (end < line.Length && GetKind(line[end]) == kind) end++;
            MoveTo(position with { Column = start });
            MoveTo(position with { Column = end }, true);
        }

        #endregion

        #region Editing

        /// <summary>Replaces the selected text.</summary>
        public void Insert(string text, bool isTyping = false) => SetCaret(Document.Replace(Selection, text, isTyping), false);

        private void Delete(TextRange range, bool isTyping)
        {
            preferredX = null;
            if (!range.IsEmpty) SetCaret(Document.Replace(range, "", isTyping), false);
        }

        private void InsertLine()
        {
            var range = Selection;
            var line = Document.Lines[range.Start.Line];
            var continuation = language.Continue(line);
            var isAtEnd = range.IsEmpty && caret.Column == line.Length;
            // A second Enter ends the list
            if (isAtEnd && continuation.IsEmpty) MoveTo(Document.Replace(new TextRange(caret with { Column = 0 }, caret), ""));
            else Insert("\n" + (range.Start.Column >= continuation.Prefix.Length ? continuation.Prefix : ""));
            Document.EndTyping();
        }

        private void Indent(bool isLess)
        {
            var range = Selection;
            if (!isLess && range.Start.Line == range.End.Line && language.Continue(Document.Lines[caret.Line]) is { Prefix: var prefix } && string.IsNullOrWhiteSpace(prefix))
            {
                Insert(Indentation);
                return;
            }

            // Both ends of the selection move with their lines
            var (newAnchor, newCaret) = (anchor, caret);
            using (Document.BeginGroup())
            {
                for (int i = range.Start.Line; i <= range.End.Line; i++)
                {
                    // An untouched last line only looks selected
                    if (i > range.Start.Line && i == range.End.Line && range.End.Column == 0) break;
                    var line = Document.Lines[i];
                    var change = isLess ? -line.TakeWhile(x => x == ' ').Take(Indentation.Length).Count() : line.Length > 0 || range.IsEmpty ? Indentation.Length : 0;
                    if (isLess && line.StartsWith('\t')) change = -1;
                    var start = new TextPosition(i, 0);
                    if (change > 0) Document.Replace(new TextRange(start, start), Indentation);
                    else Document.Replace(new TextRange(start, start with { Column = -change }), "");
                    if (newAnchor.Line == i) newAnchor = newAnchor with { Column = Math.Max(0, newAnchor.Column + change) };
                    if (newCaret.Line == i) newCaret = newCaret with { Column = Math.Max(0, newCaret.Column + change) };
                }
            }
            MoveTo(newAnchor);
            MoveTo(newCaret, true);
        }

        // Puts the text around the selection, or removes it if it is already there
        private void Enclose(string text)
        {
            var range = Selection;
            if (range.Start.Line != range.End.Line) return;
            var line = Document.Lines[range.Start.Line];
            var (start, end) = (range.Start.Column, range.End.Column);

            // *** is both ** and *, but ** does not contain *
            var symbol = text[0];
            var around = Math.Min(line[..start].Reverse().TakeWhile(x => x == symbol).Count(), line[end..].TakeWhile(x => x == symbol).Count());
            var isEnclosed = text.Length == 1 ? around % 2 == 1 : around >= text.Length;

            var change = isEnclosed ? -text.Length : text.Length;
            var outer = isEnclosed ? new TextRange(range.Start with { Column = start - text.Length }, range.End with { Column = end + text.Length }) : range;
            var content = Document.GetText(range);
            Document.EndTyping();
            Document.Replace(outer, isEnclosed ? content : text + content + text);
            MoveTo(range.Start with { Column = start + change });
            MoveTo(range.End with { Column = end + change }, true);
        }

        public void Undo()
        {
            if (Document.Undo() is TextPosition position) MoveTo(position);
        }

        public void Redo()
        {
            if (Document.Redo() is TextPosition position) MoveTo(position);
        }

        private async void Copy(bool isCut)
        {
            if (Selection.IsEmpty) return;
            var range = Selection;
            var text = Document.GetText(range);
            if (!await ClipboardText.TrySet(this, text.Replace("\n", Environment.NewLine)) || !isCut) return;
            // Only what is in the clipboard now. Meanwhile something else can have been selected or written
            if (Selection == range && Document.GetText(range) == text) Delete(range, false);
        }

        private async void Paste()
        {
            if (await ClipboardText.TryGet(this) is not { Length: > 0 } text) return;
            Document.EndTyping();
            Insert(text);
        }

        #endregion

        #region Input

        protected override void OnGotFocus(GotFocusEventArgs e)
        {
            base.OnGotFocus(e);
            RestartBlinking();
            InvalidateVisual();
        }

        protected override void OnLostFocus(RoutedEventArgs e)
        {
            base.OnLostFocus(e);
            blinking.Stop();
            completions.Hide();
            InvalidateVisual();
        }

        protected override void OnTextInput(TextInputEventArgs e)
        {
            base.OnTextInput(e);
            if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            preferredX = null;
            Insert(e.Text, true);
            ShowCompletions(true);
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            // AltGr is reported as Ctrl and Alt, but only writes characters
            if (e.Handled || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
            var isCommand = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            var isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

            var action = GetCompletionCommand(e.Key, isCommand) ?? GetMovement(e.Key, isCommand, isShift) ?? (isCommand ? GetCommand(e.Key, isShift) : GetEdit(e.Key, isShift)) ?? (e.Key is Key.Back or Key.Delete ? () => DeleteNext(e.Key == Key.Back, isCommand) : null);
            if (action is null) return;
            action();
            e.Handled = true;
        }

        private Action? GetMovement(Key key, bool isCommand, bool isShift) => key switch
        {
            // Without shift, the caret goes to the end of the selection
            Key.Left => () => MoveTo(!Selection.IsEmpty && !isShift && !isCommand ? Selection.Start : GetPrevious(caret, isCommand), isShift),
            Key.Right => () => MoveTo(!Selection.IsEmpty && !isShift && !isCommand ? Selection.End : GetNext(caret, isCommand), isShift),
            Key.Up when !isCommand => () => MoveVertically(-1, isShift),
            Key.Down when !isCommand => () => MoveVertically(1, isShift),
            Key.PageUp => () => MoveVertically(-scroll.Viewport.Height * 0.9, isShift),
            Key.PageDown => () => MoveVertically(scroll.Viewport.Height * 0.9, isShift),
            Key.Home => () => MoveTo(isCommand ? default : lines.GetRow(caret).Start, isShift),
            Key.End => () => MoveTo(isCommand ? Document.End : lines.GetRow(caret).End, isShift),
            _ => null,
        };

        private Action? GetCommand(Key key, bool isShift) => key switch
        {
            Key.A => SelectAll,
            Key.C or Key.Insert => () => Copy(false),
            Key.X => () => Copy(true),
            Key.V => Paste,
            Key.Z when isShift => Redo,
            Key.Z => Undo,
            Key.Y => Redo,
            >= Key.A and <= Key.Z when language.Enclosings.TryGetValue((char)('A' + (key - Key.A)), out var text) => () => Enclose(text),
            _ => null,
        };

        private Action? GetEdit(Key key, bool isShift) => key switch
        {
            Key.Enter => InsertLine,
            Key.Tab => () => Indent(isShift),
            Key.Insert when isShift => Paste,
            Key.Delete when isShift => () => Copy(true),
            _ => null,
        };

        private void DeleteNext(bool isBackwards, bool isWord)
        {
            var isListShown = completions.Shown is not null;
            var range = !Selection.IsEmpty ? Selection : TextRange.Between(caret, isBackwards ? GetPrevious(caret, isWord) : GetNext(caret, isWord));
            Delete(range, isBackwards && !isWord && Selection.IsEmpty && range.Start.Line == range.End.Line);
            if (isListShown) ShowCompletions(true);
        }

        private TextPosition GetPosition(PointerEventArgs e) => lines.GetPosition(e.GetPosition(this) - GetOrigin());

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus();
            var position = GetPosition(e);
            var properties = e.GetCurrentPoint(this).Properties;
            if (properties.IsRightButtonPressed)
            {
                // The menu belongs to the selection
                var isSelected = position >= Selection.Start && position <= Selection.End;
                if (Selection.IsEmpty || !isSelected) MoveTo(position);
            }
            if (!properties.IsLeftButtonPressed) return;

            if (e.ClickCount == 2)
            {
                SelectWord(position);
            }
            else if (e.ClickCount > 2)
            {
                MoveTo(position with { Column = 0 });
                MoveTo(position with { Column = Document.Lines[position.Line].Length }, true);
            }
            else
            {
                MoveTo(position, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                isSelecting = true;
                e.Pointer.Capture(this);
            }
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (isSelecting && GetPosition(e) is var position && position != caret) MoveTo(position, true);
            if (marks.Count > 0 || markMessage is not null) UpdateToolTip(e.GetPosition(this));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            isSelecting = false;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            isSelecting = false;
        }

        private ContextMenu CreateMenu()
        {
            MenuItem Create(string text, string gesture, Action action)
            {
                var item = new MenuItem { Header = text, InputGesture = KeyGesture.Parse(gesture) };
                item.Click += (_, _) => action();
                return item;
            }
            var cut = Create("Cut", "Ctrl+X", () => Copy(true));
            var copy = Create("Copy", "Ctrl+C", () => Copy(false));
            var menu = new ContextMenu { ItemsSource = new Control[] { cut, copy, Create("Paste", "Ctrl+V", Paste), new Separator(), Create("Select all", "Ctrl+A", SelectAll) } };
            menu.Opening += (_, _) => cut.IsEnabled = copy.IsEnabled = !Selection.IsEmpty;
            return menu;
        }

        #endregion
    }
}
