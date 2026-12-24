using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;

namespace Skmr.Editor.MotionGraphics.UI.Views.Files
{
    /// <summary>A video of the project in the list, with the state of its analysis</summary>
    internal class VideoRow : UserControl
    {
        private readonly VideosViewModel vm;
        private readonly string path;
        private readonly Image image = new() { Stretch = Stretch.Uniform };
        private readonly TextBlock state = new() { FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, MinWidth = 0, Height = 3, MinHeight = 3 };

        public VideoRow(VideosViewModel vm, string path, string name)
        {
            this.vm = vm;
            this.path = path;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("64,*"),
                Margin = new(0, 2),
                Children =
                {
                    new Border { Width = 64, Height = 36, Background = Palette.Track, Child = image }.Col(0),
                    new StackPanel
                    {
                        Spacing = 2,
                        Margin = new(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Children = { new TextBlock { Text = name, FontSize = 12, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis }, state, progress },
                    }.Col(1),
                },
            };
            AttachedToVisualTree += (_, _) =>
            {
                vm.VideoChanged += Update;
                Update(null);
            };
            DetachedFromVisualTree += (_, _) => vm.VideoChanged -= Update;
        }

        private void Update(VideoViewModel? changed)
        {
            if (vm.Find(path) is not VideoViewModel video || changed is not null && changed != video) return;
            image.Source = video.Thumbnail;
            state.Text = video.Error ?? (video.Info is null ? "Loading" : VideoTexts.GetState(video));
            // Only the beginning is visible in the narrow list
            ToolTip.SetTip(state, video.Error ?? video.AnalysisError);
            state.Foreground = video.Error is not null || video.AnalysisError is not null ? Palette.Error : Palette.DimText;
            progress.IsVisible = video.State == AnalysisState.Running;
            progress.Value = video.Progress;
        }
    }
}
