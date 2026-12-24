using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Videos
{
    /// <summary>The list of the videos with the state of their analysis</summary>
    internal class VideoListControl : UserControl
    {
        private readonly VideosViewModel vm;
        private readonly StackPanel list = new();
        private readonly Dictionary<VideoViewModel, VideoItem> items = [];

        public VideoListControl(VideosViewModel vm, Action selectFiles)
        {
            this.vm = vm;

            var game = Palette.CreateComboBox();
            game.ItemsSource = VideosViewModel.Games.Select(x => x.Name);
            game.SelectedIndex = 0;
            game.SelectionChanged += (_, _) => vm.Game = VideosViewModel.Games[game.SelectedIndex];
            var gameRow = new PropertyRow("Search features of", game);
            ToolTip.SetTip(gameRow, "Used by the next analysis. Motion is always measured.");

            var add = Palette.CreateButton("Add videos…", "Or drop them here from the file explorer", selectFiles);
            var analyze = Palette.CreateButton("Analyze all", "All videos without an analysis", vm.AnalyzeAll);
            add.Background = analyze.Background = Palette.Item;

            var hint = new TextBlock
            {
                Text = "Drop videos or folders here",
                FontSize = 12,
                Foreground = Palette.DimText,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new(8, 40),
            };

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,1,*"),
                Children =
                {
                    new StackPanel
                    {
                        Margin = new(0, 0, 0, 8),
                        Children =
                        {
                            Palette.CreateTitle("Videos"),
                            gameRow,
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(24, 4, 8, 0) }.With(add, analyze),
                        },
                    }.Row(0),
                    new Border { Background = Palette.Border }.Row(1),
                    new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = new Panel { Children = { hint, list } } }.Row(2),
                },
            };

            void Update()
            {
                foreach (var old in items.Keys.Except(vm.Videos).ToArray()) items.Remove(old);
                list.Children.Clear();
                foreach (var video in vm.Videos)
                {
                    if (!items.TryGetValue(video, out var item)) items.Add(video, item = new VideoItem(vm, video));
                    list.Children.Add(item);
                }
                hint.IsVisible = vm.Videos.Count == 0;
                Refresh();
            }
            void Refresh()
            {
                foreach (var item in items.Values) item.Refresh();
            }
            vm.ListChanged += Update;
            vm.SelectionChanged += Refresh;
            vm.VideoChanged += video =>
            {
                if (items.TryGetValue(video, out var item)) item.Refresh();
            };
            Update();
        }
    }

    internal class VideoItem : Border
    {
        private readonly VideosViewModel vm;
        private readonly VideoViewModel video;
        private readonly Image image = new() { Stretch = Stretch.Uniform };
        private readonly TextBlock format = CreateText();
        private readonly TextBlock state = CreateText();
        private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, MinWidth = 0, Height = 3, MinHeight = 3 };

        public VideoItem(VideosViewModel vm, VideoViewModel video)
        {
            this.vm = vm;
            this.video = video;

            var remove = Palette.CreateButton("✕", "Remove from the project, the file is not deleted", () => vm.Remove(video));
            remove.Foreground = Palette.DimText;
            ToolTip.SetTip(this, video.Path);
            BorderBrush = Palette.Border;
            BorderThickness = new(0, 0, 0, 1);
            Padding = new(8, 6);
            Cursor = new Cursor(StandardCursorType.Hand);
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("96,*,Auto"),
                Children =
                {
                    new Border { Width = 96, Height = 54, Background = Palette.Track, Child = image }.Col(0),
                    new StackPanel
                    {
                        Spacing = 3,
                        Margin = new(10, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock { Text = video.Name, FontSize = 12, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis },
                            format,
                            state,
                            progress,
                        },
                    }.Col(1),
                    remove.Col(2),
                },
            };
            PointerPressed += (_, _) => vm.Select(video);
        }

        private static TextBlock CreateText() => new() { FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis };

        public void Refresh()
        {
            Background = video == vm.Selected ? Palette.Selected : Brushes.Transparent;
            image.Source = video.Thumbnail;
            format.Text = video.Error is not null ? "Can not be used" : video.Info is { } info ? VideoTexts.GetFormat(info) : "Loading";
            state.Text = video.Error ?? VideoTexts.GetState(video);
            state.Foreground = video.Error is not null || video.AnalysisError is not null ? Palette.Error : Palette.DimText;
            progress.IsVisible = video.State == AnalysisState.Running;
            progress.Value = video.Progress;
        }
    }
}
