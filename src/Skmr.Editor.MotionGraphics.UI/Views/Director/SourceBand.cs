using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views.Director
{
    /// <summary>Connects the selected clip with the part of the file that it shows. Lies above both timelines.</summary>
    internal class SourceBand : Control
    {
        private static readonly IBrush fill = new SolidColorBrush(((ISolidColorBrush)Palette.Accent).Color, 0.28);

        private readonly DirectorViewModel vm;
        private readonly AnalysisTimeline analysis;
        private readonly TimelineView video;
        private readonly TimelineView source;
        private readonly double headerWidth;

        public SourceBand(DirectorViewModel vm, AnalysisTimeline analysis, TimelineView video, TimelineView source, double headerWidth)
        {
            (this.vm, this.analysis, this.video, this.source, this.headerWidth) = (vm, analysis, video, source, headerWidth);
            IsHitTestVisible = false;
            ClipToBounds = true;
            video.ScaleChanged += InvalidateVisual;
            source.ScaleChanged += InvalidateVisual;
            vm.ExampleChanged += InvalidateVisual;
        }

        public override void Render(DrawingContext context)
        {
            if (vm.SelectedClip is not { } clip || analysis.Range is not var (start, end) || !source.IsVisible) return;
            if (video.TranslatePoint(default, this) is not Point above || source.TranslatePoint(default, this) is not Point below) return;

            // Nothing is drawn over the names
            using var area = context.PushClip(new Rect(headerWidth, 0, Math.Max(0, Bounds.Width - headerWidth), Bounds.Height));
            var (left, right) = (video.GetX(clip.Start), video.GetX(clip.End));
            var (sourceLeft, sourceRight) = (source.GetX(start), Math.Max(source.GetX(start) + 2, source.GetX(end)));
            var top = above.Y + video.Bounds.Height - TimelineView.BarHeight;
            var middle = (top + below.Y) / 2;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(left, top), true);
                g.CubicBezierTo(new Point(left, middle), new Point(sourceLeft, middle), new Point(sourceLeft, below.Y));
                g.LineTo(new Point(sourceRight, below.Y));
                g.CubicBezierTo(new Point(sourceRight, middle), new Point(right, middle), new Point(right, top));
                g.EndFigure(true);
            }
            context.DrawGeometry(fill, new Pen(Palette.Accent), geometry);
            context.DrawRectangle(fill, new Pen(Palette.Accent), new Rect(sourceLeft, below.Y, sourceRight - sourceLeft, Math.Max(0, source.Bounds.Height - TimelineView.BarHeight)));
        }
    }
}
