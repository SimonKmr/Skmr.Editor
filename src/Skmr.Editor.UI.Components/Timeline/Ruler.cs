using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.UI.Components.Timeline
{
    /// <summary>Shows the time and moves the playhead.</summary>
    internal class Ruler : Control
    {
        private const double MinimumLabelDistance = 70;
        private const double MinimumTickDistance = 6;
        private const double CacheHeight = 3;

        private readonly ITimeline timeline;
        private readonly TimelineScale scale;
        private PositionDrag? drag;

        public Ruler(ITimeline timeline, TimelineScale scale)
        {
            this.timeline = timeline;
            this.scale = scale;
            ClipToBounds = true;
        }

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Palette.Background, new Rect(Bounds.Size));

            var second = timeline.PositionsPerSecond;
            // Parts of a second first, then whole seconds
            int[] steps = [1, 2, 5, 10, 15, 30, .. new[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 }.Select(x => x * second)];
            var useful = steps.Where(x => x < second && second % x == 0 || x >= second).Order().ToArray();
            var labelStep = useful.FirstOrDefault(x => x * scale.PixelsPerFrame >= MinimumLabelDistance, useful[^1]);
            var tickStep = useful.FirstOrDefault(x => x * scale.PixelsPerFrame >= MinimumTickDistance && labelStep % x == 0, labelStep);

            var height = Bounds.Height;
            var pen = new Pen(Palette.WithAlpha(90));
            var end = Math.Min(timeline.VisibleLength, scale.ToFrame(Bounds.Width));

            for (var i = (int)Math.Max(0, scale.ToFrame(0)) / tickStep * tickStep; i <= end; i += tickStep)
            {
                var x = Math.Round(scale.ToX(i)) + 0.5;
                var isLabel = i % labelStep == 0;
                context.DrawLine(pen, new Point(x, height * (isLabel ? 0.45 : 0.75)), new Point(x, height));
                if (!isLabel) continue;

                var text = i % second == 0 ? $"{i / second / 60}:{i / second % 60:00}s" : timeline.FormatPart(i % second);
                context.DrawText(CreateText(text, Palette.DimText), new Point(x + 4, 1));
            }

            foreach (var (start, stop) in timeline.CachedRanges)
            {
                var left = Math.Max(0, scale.ToX(start));
                var right = Math.Min(Bounds.Width, scale.ToX(stop));
                if (right > left) context.FillRectangle(Palette.Cached, new Rect(left, height - CacheHeight, right - left, CacheHeight));
            }

            var playhead = scale.ToX(timeline.Position);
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
            e.Pointer.Capture(this);
            drag = new PositionDrag(timeline, GetPointer(e));
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            drag?.Move(GetPointer(e));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            drag = null;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            drag = null;
        }

        private TimelinePointer GetPointer(PointerEventArgs e) => new(e.GetPosition(this), e.GetPosition(this), scale, e.KeyModifiers, 1);
    }
}
