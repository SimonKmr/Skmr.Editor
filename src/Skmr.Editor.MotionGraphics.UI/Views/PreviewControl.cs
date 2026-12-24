using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Videos;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Shows the current frame. The sequence draws directly into the bitmap that is displayed.</summary>
    internal class PreviewControl : UserControl
    {
        private readonly MainViewModel vm;
        private readonly Avalonia.Controls.Image image = new() { Stretch = Stretch.Uniform };
        private readonly TextBlock error = new()
        {
            Foreground = Palette.Error,
            FontSize = 12,
            Margin = new(8),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        private readonly PreviewVideos videos = new();
        private WriteableBitmap? bitmap;
        private bool isPending;

        public PreviewControl(MainViewModel vm)
        {
            this.vm = vm;
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.MediumQuality);
            Content = new Panel
            {
                Background = Palette.Track,
                Children = { new Border { Child = image, Margin = new(8) }, error },
            };

            vm.Document.Changed += change =>
            {
                if (change != Change.Selection) Invalidate();
            };
            vm.Playback.SoundErrorChanged += Invalidate;
            videos.Loaded += Invalidate;
            Invalidate();
        }

        /// <summary>Several changes at once are drawn a single time.</summary>
        private void Invalidate()
        {
            if (isPending) return;
            isPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                isPending = false;
                Draw();
            }, DispatcherPriority.Render);
        }

        private void Draw()
        {
            var project = vm.Document.Project;
            var size = new PixelSize(project.Width, project.Height);
            if (bitmap?.PixelSize != size)
            {
                var old = bitmap;
                bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                image.Source = bitmap;
                old?.Dispose();
            }

            try
            {
                using var buffer = bitmap.Lock();
                var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var surface = SKSurface.Create(info, buffer.Address, buffer.RowBytes);
                videos.Prepare(project);
                project.CreateSequence().DrawOn(vm.Playback.CurrentFrame, surface.Canvas);

                // Like in the exported video, which has no transparency
                surface.Canvas.DrawColor(SKColors.Black, SKBlendMode.DstOver);
                error.Text = videos.Error ?? vm.Playback.SoundError;
            }
            catch (Exception e)
            {
                error.Text = e.Message;
            }
            image.InvalidateVisual();
        }
    }
}
