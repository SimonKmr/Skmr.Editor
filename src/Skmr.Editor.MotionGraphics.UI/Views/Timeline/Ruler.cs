using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using System;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline
{
    /// <summary>Shows the time and moves the playhead.</summary>
    internal class Ruler : Control
    {
        private const double MinimumLabelDistance = 70;
        private const double MinimumTickDistance = 6;

        private readonly MainViewModel vm;
        private readonly TimelineScale scale;
        private bool isDragging;

        public Ruler(MainViewModel vm, TimelineScale scale)
        {
            this.vm = vm;
            this.scale = scale;
            ClipToBounds = true;
        }

        public static string FormatTime(int frame, int fps)
        {
            var seconds = frame / fps;
            return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}:{frame % fps:00}";
        }

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Palette.Background, new Rect(Bounds.Size));

            var fps = vm.Document.Project.Fps;
            // Frames first, then whole seconds
            int[] steps = [1, 2, 5, 10, 15, 30, .. new[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 }.Select(x => x * fps)];
            var useful = steps.Where(x => x < fps && fps % x == 0 || x >= fps).Order().ToArray();
            var labelStep = useful.FirstOrDefault(x => x * scale.PixelsPerFrame >= MinimumLabelDistance, useful[^1]);
            var tickStep = useful.FirstOrDefault(x => x * scale.PixelsPerFrame >= MinimumTickDistance && labelStep % x == 0, labelStep);

            var height = Bounds.Height;
            var pen = new Pen(Palette.WithAlpha(90));
            var end = Math.Min(vm.Document.Project.Length, scale.ToFrame(Bounds.Width));

            for (var i = (int)Math.Max(0, scale.ToFrame(0)) / tickStep * tickStep; i <= end; i += tickStep)
            {
                var x = Math.Round(scale.ToX(i)) + 0.5;
                var isLabel = i % labelStep == 0;
                context.DrawLine(pen, new Point(x, height * (isLabel ? 0.45 : 0.75)), new Point(x, height));
                if (!isLabel) continue;

                var text = i % fps == 0 ? $"{i / fps / 60}:{i / fps % 60:00}s" : $"{i % fps}f";
                context.DrawText(CreateText(text, Palette.DimText), new Point(x + 4, 1));
            }

            var playhead = scale.ToX(vm.Playback.CurrentFrame);
            var head = new StreamGeometry();
            using (var g = head.Open())
            {
                g.BeginFigure(new Point(playhead - 6, height - 12), true);
                g.LineTo(new Point(playhead + 6, height - 12));
                g.LineTo(new Point(playhead + 6, height - 6));
                g.LineTo(new Point(playhead, height));
                g.LineTo(new Point(playhead - 6, height - 6));
                g.EndFigure(true);
            }
            context.DrawGeometry(Palette.Accent, null, head);
        }

        public static FormattedText CreateText(string text, IBrush brush)
            => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, brush);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            isDragging = true;
            e.Pointer.Capture(this);
            MoveTo(e);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (isDragging) MoveTo(e);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            isDragging = false;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            isDragging = false;
        }

        private void MoveTo(PointerEventArgs e)
        {
            var frame = (int)Math.Round(scale.ToFrame(e.GetPosition(this).X));
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) frame = Track.Snap(frame, vm.Timeline.GetSnapFrames([], includePlayhead: false), scale);
            vm.Playback.GoTo(frame);
        }
    }
}
