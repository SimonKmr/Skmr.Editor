using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;
using Skmr.Editor.MotionGraphics.UI.Videos;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Shows the current frame of the composition.</summary>
    internal class PreviewControl : UserControl
    {
        private readonly MainViewModel vm;
        private readonly SkiaImage image = new();
        private readonly TextBlock error = new()
        {
            Foreground = Palette.Error,
            FontSize = 12,
            Margin = new(8),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        private readonly PreviewVideos videos = new();

        public PreviewControl(MainViewModel vm)
        {
            this.vm = vm;
            image.DrawRequested += Draw;
            Content = new Panel
            {
                Background = Palette.Track,
                Children = { new Border { Child = image, Margin = new(8) }, error },
            };

            vm.Document.Changed += change =>
            {
                if (change != Change.Selection) image.RequestDraw();
            };
            vm.Playback.SoundErrorChanged += image.RequestDraw;
            videos.Loaded += image.RequestDraw;
            image.RequestDraw();
        }

        private void Draw()
        {
            var project = vm.Document.Project;
            try
            {
                image.Draw(new PixelSize(project.Width, project.Height), canvas =>
                {
                    videos.Prepare();
                    project.CreateSequence(videos.Context).DrawOn(vm.Playback.CurrentFrame, canvas);

                    // Like in the exported video, which has no transparency
                    canvas.DrawColor(SKColors.Black, SKBlendMode.DstOver);
                });
                error.Text = videos.Error ?? vm.Playback.SoundError;
            }
            catch (Exception e)
            {
                error.Text = e.Message;
            }
        }
    }
}
