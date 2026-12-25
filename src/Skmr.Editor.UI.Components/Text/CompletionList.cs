using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.UI.Components.Text
{
    /// <summary>The list below the caret. The editor keeps the focus, so that writing can go on.</summary>
    internal class CompletionList
    {
        private const double RowHeight = 24;
        private const int VisibleRows = 8;

        private readonly Popup popup;
        private readonly StackPanel rows = new();
        private readonly ScrollViewer scroll;
        private int selected;

        public TextCompletions? Shown { get; private set; }
        public TextCompletion? Selected => Shown?.Items[selected];

        public event Action<TextCompletion>? Chosen;

        /// <param name="editor">Contains the popup and is the reference for its place</param>
        public CompletionList(Control editor, Panel parent)
        {
            scroll = new ScrollViewer { Content = rows, MaxHeight = VisibleRows * RowHeight, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            popup = new Popup
            {
                PlacementTarget = editor,
                Placement = PlacementMode.BottomEdgeAlignedLeft,
                ShouldUseOverlayLayer = true,
                Child = new Border
                {
                    Background = Palette.Popup,
                    BorderBrush = Palette.Groove,
                    BorderThickness = new(1),
                    CornerRadius = new(4),
                    Padding = new(3),
                    MinWidth = 300,
                    Child = scroll,
                },
            };
            parent.Children.Add(popup);
        }

        /// <param name="place">Of the caret, relative to the editor</param>
        public void Show(TextCompletions completions, Rect place)
        {
            Shown = completions;
            rows.Children.Clear();
            foreach (var item in completions.Items) rows.Children.Add(CreateRow(item));
            Select(0);
            popup.PlacementRect = place;
            popup.IsOpen = true;
        }

        public void Hide()
        {
            Shown = null;
            popup.IsOpen = false;
        }

        public void Move(int offset)
        {
            if (Shown is null) return;
            var count = Shown.Items.Count;
            Select((selected + offset % count + count) % count);
        }

        private void Select(int index)
        {
            selected = index;
            for (int i = 0; i < rows.Children.Count; i++) ((Border)rows.Children[i]).Background = i == index ? Palette.Selected : Brushes.Transparent;
            var top = index * RowHeight;
            if (top < scroll.Offset.Y) scroll.Offset = new Vector(0, top);
            else if (top + RowHeight > scroll.Offset.Y + VisibleRows * RowHeight) scroll.Offset = new Vector(0, top + RowHeight - VisibleRows * RowHeight);
        }

        private Border CreateRow(TextCompletion item)
        {
            var row = new Border
            {
                Height = RowHeight,
                Padding = new(8, 0),
                CornerRadius = new(3),
                Cursor = new Cursor(StandardCursorType.Arrow),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,24,*"),
                    Children =
                    {
                        new TextBlock { Text = item.Text, MinWidth = 180, FontFamily = TextTheme.CodeFont, FontSize = 12, Foreground = Palette.Name, VerticalAlignment = VerticalAlignment.Center }.Col(0),
                        new TextBlock { Text = item.Description, FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center }.Col(2),
                    },
                },
            };
            row.PointerPressed += (_, e) =>
            {
                // Otherwise the editor would lose the focus
                e.Handled = true;
                Chosen?.Invoke(item);
            };
            return row;
        }
    }
}
