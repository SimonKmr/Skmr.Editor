using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;
using Skmr.Editor.MotionGraphics.UI.Cameras;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Videos;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views.Soundbooth
{
    /// <summary>
    /// A small window in a corner with the picture of the webcam, or with the recorded one while a take is played. It can be dragged to another corner.
    /// </summary>
    internal class WebcamView : Border
    {
        private const int PictureWidth = 224;
        private const int PictureHeight = 126;
        private static readonly IBrush hideBackground = new SolidColorBrush(Colors.Black, 0.6).ToImmutable();

        private readonly SoundboothViewModel vm;
        private readonly SkiaImage image = new();
        private readonly TextBlock message = new()
        {
            FontSize = 11,
            Foreground = Palette.DimText,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(10),
        };
        private Take? shownTake;
        private BackgroundVideoSource? recorded;
        private Point? dragStart;

        public WebcamView(SoundboothViewModel vm)
        {
            this.vm = vm;
            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = Palette.Error,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new(8),
            };
            Width = PictureWidth + 2;
            Height = PictureHeight + 2;
            Margin = new(16);
            HorizontalAlignment = HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Bottom;
            BorderThickness = new(1);
            CornerRadius = new(6);
            ClipToBounds = true;
            Background = Brushes.Black;
            Cursor = new Cursor(StandardCursorType.SizeAll);
            var hide = Palette.CreateButton("✕", "Hide the picture, the webcam still records", vm.Webcam.ToggleHidden);
            hide.HorizontalAlignment = HorizontalAlignment.Right;
            hide.VerticalAlignment = VerticalAlignment.Top;
            hide.Margin = new(4);
            hide.Padding = new(5, 2);
            hide.FontSize = 11;
            hide.Background = hideBackground;
            hide.Cursor = Cursor.Default;
            hide.IsVisible = false;
            PointerEntered += (_, _) => hide.IsVisible = !vm.Webcam.IsHidden;
            PointerExited += (_, _) => hide.IsVisible = false;
            Child = new Panel { Children = { image, message, dot, hide } };

            void Update()
            {
                var webcam = vm.Webcam;
                OpenTake(vm.Playing?.Video is null || webcam.IsHidden ? null : vm.Playing);
                // A problem has to be noticed
                IsVisible = webcam.IsHidden ? webcam.Error is not null : shownTake is not null || webcam.Selected is not null;
                dot.IsVisible = vm.IsRecording && vm.Webcam.Error is null;
                BorderBrush = dot.IsVisible ? Palette.Error : Palette.Border;
                image.RequestDraw();
            }
            vm.Changed += Update;
            vm.Webcam.Changed += Update;
            vm.Webcam.FrameReceived += image.RequestDraw;
            vm.Progressed += () =>
            {
                if (shownTake is not null) image.RequestDraw();
            };
            image.DrawRequested += Draw;
            Update();
        }

        private void OpenTake(Take? take)
        {
            if (take == shownTake) return;
            shownTake = take;
            recorded?.Dispose();
            recorded = take is null ? null : new BackgroundVideoSource(take.Video!, _ => { }, image.RequestDraw);
        }

        private void Draw()
        {
            if (!IsVisible) return;
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var size = new PixelSize((int)Math.Ceiling(PictureWidth * scaling), (int)Math.Ceiling(PictureHeight * scaling));
            if (recorded is not null)
            {
                var picture = recorded.GetImage(TimeSpan.FromSeconds(vm.PlayPosition));
                message.Text = recorded.Error;
                image.Draw(size, canvas => Draw(canvas, size, picture, isMirrored: false));
                return;
            }

            var frame = vm.Webcam.Frame;
            message.Text = vm.Webcam.Error is string error ? error + "\nClick to try again." : frame is null ? "Starting the webcam…" : null;
            image.Draw(size, canvas =>
            {
                using var picture = frame is null ? null : CreateImage(frame);
                // As in a mirror, which everyone is used to. The file is not mirrored.
                Draw(canvas, size, picture, isMirrored: true);
            });
        }

        private static SKImage CreateImage(CameraFrame frame)
        {
            var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            return SKImage.FromPixelCopy(info, frame.Pixels);
        }

        // Fills the window, cameras with another format lose a part at the edges
        private static void Draw(SKCanvas canvas, PixelSize size, SKImage? picture, bool isMirrored)
        {
            canvas.Clear(SKColors.Black);
            if (picture is null) return;
            var scale = Math.Max(size.Width / (float)picture.Width, size.Height / (float)picture.Height);
            var (width, height) = (picture.Width * scale, picture.Height * scale);
            if (isMirrored) canvas.Scale(-1, 1, size.Width / 2f, 0);
            var target = SKRect.Create((size.Width - width) / 2, (size.Height - height) / 2, width, height);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium };
            canvas.DrawImage(picture, target, paint);
        }

        #region Moving

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            dragStart = e.GetPosition((Visual)Parent!);
            e.Pointer.Capture(this);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (dragStart is not Point start) return;
            var offset = e.GetPosition((Visual)Parent!) - start;
            RenderTransform = new TranslateTransform(offset.X, offset.Y);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (dragStart is not Point start) return;
            var end = e.GetPosition((Visual)Parent!);
            if (end == start && vm.Webcam.Error is not null && !vm.IsRecording) vm.Webcam.Select(vm.Webcam.Selected);
            var area = ((Visual)Parent!).Bounds.Size;
            var center = Bounds.Center + (end - start);
            HorizontalAlignment = center.X < area.Width / 2 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            VerticalAlignment = center.Y < area.Height / 2 ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            dragStart = null;
            RenderTransform = null;
        }

        #endregion
    }
}
