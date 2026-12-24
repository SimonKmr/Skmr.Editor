using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using SkiaSharp;
using Skmr.Editor.MotionGraphics.UI.Videos;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.MotionGraphics.UI.Views.Timeline.Videos;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Timeline;

namespace Skmr.Editor.MotionGraphics.UI.Views.Videos
{
    /// <summary>Everything about the selected video: its format, a picture and the tracks of the analyzer</summary>
    internal class VideoPage : UserControl
    {
        private readonly VideosViewModel vm;
        private readonly SkiaImage image = new();
        private BackgroundVideoSource? source;
        private string? sourcePath;

        public VideoPage(VideosViewModel vm)
        {
            this.vm = vm;

            var name = Palette.CreateTitle("");
            var details = new TextBlock { FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(8, 0, 8, 8) };
            var state = new TextBlock { FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var analyze = Palette.CreateButton("", null, () =>
            {
                if (vm.Selected is not VideoViewModel video) return;
                if (video.State == AnalysisState.None) vm.Analyze(video);
                else vm.Cancel(video);
            });
            analyze.Background = Palette.Item;
            var error = new TextBlock { FontSize = 12, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, Margin = new(8), VerticalAlignment = VerticalAlignment.Bottom };
            var noTracks = new TextBlock
            {
                Text = "The tracks appear here after the analysis",
                FontSize = 12,
                Foreground = Palette.DimText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };

            var header = new Grid
            {
                Background = Palette.Background,
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    new StackPanel { Children = { name, details } }.Col(0),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new(8), Children = { state, analyze } }.Col(1),
                },
            };
            var content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,1,*,4,300"),
                Children =
                {
                    header.Row(0),
                    new Panel { Background = Palette.Track, Children = { new Border { Child = image, Margin = new(8) }, error } }.Row(2),
                    new GridSplitter { Background = Palette.Border, ResizeDirection = GridResizeDirection.Rows, Focusable = false }.Row(3),
                    new Panel { Children = { new TimelineView(new VideoTimeline(vm), 280), noTracks } }.Row(4),
                },
            };
            Background = Palette.Track;
            Content = content;

            void Update()
            {
                content.IsVisible = vm.Selected is not null;
                if (vm.Selected is not VideoViewModel video) return;

                name.Text = video.Name;
                details.Text = video.Info is { } info ? $"{VideoTexts.GetFormat(info)}   {video.Path}" : video.Path;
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
            vm.PositionChanged += image.RequestDraw;
            vm.VideoChanged += video =>
            {
                if (video != vm.Selected) return;
                Update();
                image.RequestDraw();
            };
            image.DrawRequested += () =>
            {
                if (Draw() is string problem) error.Text = problem;
            };
            Update();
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
