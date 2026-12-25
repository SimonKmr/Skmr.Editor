using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using SkiaSharp;
using Skmr.Editor.App.Files;
using Skmr.Editor.App.Videos;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Element;
using Skmr.Editor.App.Views.Timeline.Notes;
using Skmr.Editor.App.Views.Timeline.Videos;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Linq;

namespace Skmr.Editor.App.Views.Files
{
    /// <summary>Everything about the selected video: its format, a picture its sound and the tracks of the analyzer</summary>
    internal class VideoPage : UserControl, IFilePage
    {
        private readonly VideosViewModel vm;
        private readonly NotesViewModel notes;
        private readonly SkiaImage image = new();
        private BackgroundVideoSource? source;
        private string? sourcePath;

        public FileKind Kind => FileKind.Video;
        Control IFilePage.Content => this;

        public VideoPage(FilesViewModel files, VideosViewModel vm, NotesViewModel notes, FileDetailsViewModel details)
        {
            (this.vm, this.notes) = (vm, notes);

            var game = Palette.CreateComboBox();
            game.ItemsSource = VideosViewModel.Games.Select(x => x.Name);
            game.SelectedIndex = 0;
            game.VerticalAlignment = VerticalAlignment.Center;
            game.SelectionChanged += (_, _) => vm.Game = VideosViewModel.Games[game.SelectedIndex];
            var gameName = new TextBlock { Text = "Search features of", FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(gameName, "Used by the next analysis. Motion and loudness are always measured.");
            var state = new TextBlock { FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var analyze = Palette.CreateButton("", null, () =>
            {
                if (vm.Selected is not VideoViewModel video) return;
                if (video.State == AnalysisState.None) vm.Analyze(video);
                else vm.Cancel(video);
            });
            var analyzeAll = Palette.CreateButton("Analyze all", "All videos of the project without an analysis", vm.AnalyzeAll);
            analyze.Background = analyzeAll.Background = Palette.Item;
            var error = new TextBlock { FontSize = 12, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, Margin = new(8), VerticalAlignment = VerticalAlignment.Bottom };
            var noTracks = new TextBlock
            {
                Text = "The tracks of the analyzer appear here after the analysis",
                FontSize = 12,
                Foreground = Palette.DimText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                // Below the rows that every video has
                Margin = new(0, 0, 0, TimelineView.BarHeight + 40),
                IsHitTestVisible = false,
            };

            var header = new FileHeader(files, details, state, gameName, game, analyze, analyzeAll);
            var content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,1,*,4,300"),
                Children =
                {
                    header.Row(0),
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        Children =
                        {
                            new Panel { Background = Palette.Track, Children = { new Border { Child = image, Margin = new(8) }, error } }.Col(0),
                            // Not next to the timeline, which needs the complete width
                            new DetailsView(details, notes, isBelow: false, new(() => vm.Selected?.Time ?? default, () => vm.Selected?.Info?.Duration ?? default)).Col(1),
                        },
                    }.Row(2),
                    new GridSplitter { Background = Palette.Border, ResizeDirection = GridResizeDirection.Rows, Focusable = false }.Row(3),
                    new Panel { Children = { new TimelineView(new VideoTimeline(vm, notes), 280), noTracks } }.Row(4),
                },
            };
            Background = Palette.Track;
            Content = content;

            void Update()
            {
                // For a single one there is the other button
                analyzeAll.IsVisible = vm.Videos.Count(x => x.Analysis is null && x.Info is not null && x.State == AnalysisState.None) > 1;
                if (vm.Selected is not VideoViewModel video) return;

                header.SetDetails(video.Info is { } info ? VideoTexts.GetFormat(info) : null);
                state.Text = VideoTexts.GetState(video);
                state.Foreground = video.AnalysisError is not null ? Palette.Error : Palette.DimText;
                analyze.IsEnabled = video.Info is not null;
                analyze.Content = video.State != AnalysisState.None ? "Cancel" : video.Analysis is null ? "Analyze" : "Analyze again";
                noTracks.IsVisible = video.Tracks.Count == 0 && video.Error is null;
                image.IsVisible = video.Error is null;
                error.Text = video.Error;
            }

            vm.SelectionChanged += () =>
            {
                Update();
                image.RequestDraw();
            };
            vm.VideosChanged += Update;
            vm.PositionChanged += image.RequestDraw;
            vm.VideoChanged += video =>
            {
                Update();
                if (video == vm.Selected) image.RequestDraw();
            };
            image.DrawRequested += () =>
            {
                if (Draw() is string problem) error.Text = problem;
            };
            Update();
        }

        public Action? GetCommand(Key key, bool isShift)
        {
            if (vm.Selected is not VideoViewModel video) return null;
            var step = isShift ? VideoViewModel.PositionsPerSecond : 1;
            return key switch
            {
                Key.Left => () => vm.GoTo(video.Position - step),
                Key.Right => () => vm.GoTo(video.Position + step),
                Key.Home => () => vm.GoTo(0),
                Key.End => () => vm.GoTo(video.Length - 1),
                _ => NoteRows.GetCommand(notes, key, video.Time),
            };
        }

        /// <returns>Why there is no picture, null without problems</returns>
        private string? Draw()
        {
            var video = vm.Selected;
            if (video?.Path != sourcePath)
            {
                source?.Dispose();
                source = null;
                sourcePath = video?.Path;
            }
            if (video?.Info is not VideoInfo info || video.Error is not null) return null;

            source ??= new BackgroundVideoSource(video.Path, _ => { }, image.RequestDraw);
            var picture = source.GetImage(video.Time);
            image.Draw(new PixelSize(info.Width, info.Height), canvas =>
            {
                if (picture is null) canvas.Clear(SKColors.Black);
                else canvas.DrawImage(picture, 0, 0);
            });
            return source.Error;
        }
    }
}
