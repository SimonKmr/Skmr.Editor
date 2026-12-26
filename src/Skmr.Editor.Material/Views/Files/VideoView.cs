using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;
using Skmr.Editor.Material.Videos;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The picture of the selected video at its playhead</summary>
    public class VideoView : Panel
    {
        private readonly VideosViewModel vm;
        private readonly SkiaImage image = new();
        private BackgroundVideoSource? source;
        private string? sourcePath;
        private bool isActive = true;

        /// <summary>A program that shows it only sometimes can switch it off meanwhile, so that no pictures are decoded.</summary>
        public bool IsActive
        {
            get => isActive;
            set
            {
                if (isActive == value) return;
                isActive = value;
                image.RequestDraw();
            }
        }

        /// <summary>Draws something on the picture, in its pixels. <see cref="Redraw"/> has to be called when it changed.</summary>
        public Action<SKCanvas>? Overlay { get; init; }

        public VideoView(VideosViewModel vm)
        {
            this.vm = vm;
            var error = new TextBlock { FontSize = 12, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, Margin = new(8), VerticalAlignment = VerticalAlignment.Bottom };
            Background = Palette.Track;
            Children.AddRange([new Border { Child = image, Margin = new(8) }, error]);

            void Update()
            {
                image.IsVisible = vm.Selected is { Error: null };
                error.Text = vm.Selected?.Error;
                image.RequestDraw();
            }
            vm.SelectionChanged += Update;
            vm.PositionChanged += image.RequestDraw;
            vm.VideoChanged += video =>
            {
                if (video == vm.Selected) Update();
            };
            image.DrawRequested += () =>
            {
                if (isActive && Draw() is string problem) error.Text = problem;
            };
            Update();
        }

        public void Redraw() => image.RequestDraw();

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
                Overlay?.Invoke(canvas);
            });
            return source.Error;
        }
    }
}
