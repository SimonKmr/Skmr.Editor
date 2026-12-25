using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Files;
using Skmr.Editor.UI.Components;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Soundbooth
{
    /// <summary>All passages of the script below their headings, and which ones are already recorded</summary>
    internal class PassageList : UserControl
    {
        private readonly SoundboothViewModel vm;
        private readonly StackPanel rows = new() { Margin = new(8, 0, 8, 12) };

        public PassageList(MainViewModel main)
        {
            vm = main.Soundbooth;
            var count = new TextBlock { FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 6, 16, 0) };
            var title = Palette.CreateTitle("Script");
            title.Margin = new(16, 12, 8, 6);
            Background = Palette.Background;
            // Otherwise the keys would still belong to the text box
            PointerPressed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,Auto,*"),
                Children =
                {
                    new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { title.Col(0), count.Col(1) } }.Row(0),
                    new ScriptBox(main) { Margin = new(16, 2, 16, 4) }.Row(1),
                    new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = rows }.Row(2),
                },
            };

            Passage? shown = null;
            void Update()
            {
                count.Text = vm.Passages.Count == 0 ? "" : $"{vm.Passages.Count(x => x.State == PassageState.Recorded)} of {vm.Passages.Count} recorded";
                rows.Children.Clear();
                string? section = null;
                Control? selected = null;
                foreach (var passage in vm.Passages)
                {
                    if (passage.Section != section && passage.Section != "") rows.Children.Add(CreateSection(passage.Section));
                    section = passage.Section;
                    var row = CreateRow(passage);
                    if (passage == vm.Selected) selected = row;
                    rows.Children.Add(row);
                }
                if (selected is null || shown?.Number == vm.Selected!.Number) return;
                shown = vm.Selected;
                // It is arranged later
                Dispatcher.UIThread.Post(selected.BringIntoView, DispatcherPriority.Loaded);
            }
            vm.Changed += Update;
            Update();
        }

        private static TextBlock CreateSection(string text) => new()
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.Text,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new(8, 10, 8, 6),
        };

        private Border CreateRow(Passage passage)
        {
            var isSelected = passage == vm.Selected;
            var (brush, state) = passage switch
            {
                _ when isSelected && vm.IsRecording => (Palette.Error, "Recording"),
                { State: PassageState.Recorded, Take: { } take } => (Palette.GraphicAccent, VideoTexts.GetDuration(TimeSpan.FromSeconds(take.UsedLength))),
                { State: PassageState.TextChanged } => (Palette.Snap, "Text changed"),
                _ => (Palette.WithAlpha(60), "Open"),
            };
            var isProblem = brush == Palette.Error || brush == Palette.Snap;
            TextBlock CreateText(string text, IBrush foreground, double size = 12) => new()
            {
                Text = text,
                FontSize = size,
                Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var row = new Border
            {
                Height = 34,
                Padding = new Thickness(8, 0),
                CornerRadius = new(3),
                Background = isSelected ? Palette.Selected : Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("16,20,*,Auto"),
                    Children =
                    {
                        new Ellipse { Width = 8, Height = 8, Fill = brush, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center }.Col(0),
                        CreateText($"{passage.Number}", Palette.DimText).Col(1),
                        CreateText(passage.Text.Replace('\n', ' '), Palette.Text).Col(2),
                        CreateText(state, isProblem ? brush : Palette.DimText, 11).Col(3).Margin(10, 0, 0, 0),
                    },
                },
            };
            row.PointerPressed += (_, _) => vm.Select(passage);
            return row;
        }
    }
}
