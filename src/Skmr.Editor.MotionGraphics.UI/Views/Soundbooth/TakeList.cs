using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Files;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Soundbooth
{
    /// <summary>The takes of the selected passage, the newest one is at the top</summary>
    internal class TakeList : UserControl
    {
        private static readonly IBrush usedBackground = new SolidColorBrush(new Color(255, 0x1A, 0x20, 0x32)).ToImmutable();

        private readonly SoundboothViewModel vm;
        private readonly StackPanel list = new() { Spacing = 8, Margin = new(12, 0, 12, 12) };

        // Shows errors that are only known after the file was opened
        private readonly List<Action> updates = [];

        public TakeList(SoundboothViewModel vm)
        {
            this.vm = vm;
            var title = Palette.CreateTitle("Takes");
            title.Margin = new(12, 12, 8, 6);
            var number = new TextBlock { FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 6, 12, 0) };
            Background = Palette.Background;
            // Otherwise the keys would still belong to the text box
            PointerPressed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children =
                {
                    new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { title.Col(0), number.Col(1) } }.Row(0),
                    new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = list }.Row(1),
                },
            };

            void Update()
            {
                number.Text = vm.Selected is null ? "" : $"Passage {vm.Selected.Number}";
                updates.Clear();
                list.Children.Clear();
                if (vm.IsRecording) list.Children.Add(CreateRecording());
                var recording = vm.Selected?.Recording;
                foreach (var take in Enumerable.Reverse(recording?.Takes ?? [])) list.Children.Add(CreateTake(take, take == recording!.Used));
                if (list.Children.Count == 0 && vm.Selected is not null) list.Children.Add(CreateText("Nothing was recorded yet", Palette.DimText));
                foreach (var update in updates) update();
            }
            vm.Changed += Update;
            vm.Progressed += () =>
            {
                foreach (var update in updates) update();
            };
            Update();
        }

        private static TextBlock CreateText(string text, IBrush brush, bool isBold = false) => new()
        {
            Text = text,
            FontSize = 12,
            FontWeight = isBold ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = brush,
            VerticalAlignment = VerticalAlignment.Center,
        };

        private static Border CreateCard(Control content, IBrush border, IBrush? background = null) => new()
        {
            Background = background ?? Palette.WithAlpha(8),
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new(4),
            Padding = new Thickness(10, 8),
            Child = content,
        };

        private Border CreateRecording() => CreateCard(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }.With(
            new Ellipse { Width = 8, Height = 8, Fill = Palette.Error, VerticalAlignment = VerticalAlignment.Center },
            CreateText($"Take {vm.NextTake}", Palette.Text, isBold: true),
            CreateText("Recording…", Palette.Error)), Palette.Error);

        private Border CreateTake(Take take, bool isUsed)
        {
            var play = Palette.CreateButton(vm.Playing == take ? "■" : "▶", "Play or stop", () => vm.TogglePlaying(take));
            var length = CreateText("", Palette.DimText);
            var strip = new TakeStrip(vm, canTrim: false) { Height = 28, Take = take };
            var error = CreateText("", Palette.Error);
            error.TextWrapping = TextWrapping.Wrap;

            Control state;
            if (isUsed) state = CreateText("✓ Used", Palette.Accent);
            else
            {
                var use = Palette.CreateButton("Use", "Uses this take for the passage", () => vm.Use(take));
                use.Background = Palette.Item;
                use.IsHitTestVisible = !vm.IsRecording;
                use.Opacity = vm.IsRecording ? 0.4 : 1;
                state = use;
            }
            play.IsHitTestVisible = !vm.IsRecording;
            play.Opacity = vm.IsRecording ? 0.4 : 1;

            updates.Add(() =>
            {
                length.Text = VideoTexts.GetDuration(TimeSpan.FromSeconds(take.UsedLength)) + (take.Video is null ? "" : "  ·  Webcam");
                error.Text = vm.GetFile(take).Error;
                error.IsVisible = error.Text is not null;
                strip.IsVisible = !error.IsVisible;
                strip.InvalidateVisual();
            });

            var card = CreateCard(new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                        Height = 24,
                        Children =
                        {
                            play.Col(0),
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(6, 0) }.With(CreateText($"Take {take.Number}", Palette.Text, isBold: true), length).Col(1),
                            state.Col(2),
                        },
                    },
                    strip,
                    error,
                },
            }, isUsed ? Palette.Accent : Palette.Border, isUsed ? usedBackground : null);

            var remove = new MenuItem { Header = "Remove take", IsEnabled = !vm.IsRecording };
            ToolTip.SetTip(remove, "The file is not deleted");
            remove.Click += (_, _) => vm.Remove(take);
            card.ContextMenu = new ContextMenu { Items = { remove } };
            return card;
        }
    }
}
