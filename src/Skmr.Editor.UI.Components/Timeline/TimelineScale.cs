using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.UI.Components.Timeline
{
    /// <summary>The visible range of the timeline, shared by the ruler and the tracks</summary>
    public class TimelineScale
    {
        /// <summary>Space around the frames, so that the first and last keyframe are fully visible</summary>
        private const double Margin = 12;
        private const double MaximumPixelsPerFrame = 60;
        private const double SnapDistance = 8;

        /// <summary>A shorter distance is still a click, in pixels</summary>
        public const double DragThreshold = 3;

        private double width = 1;
        private int length = 1;

        /// <summary>First visible frame</summary>
        public double Start { get; private set; }
        public double PixelsPerFrame { get; private set; } = 1;

        /// <summary>Of the visible part</summary>
        public double Width => width;
        public double VisibleFrames => Math.Max(1, width - 2 * Margin) / PixelsPerFrame;
        public double MaximumStart => Math.Max(0, length - VisibleFrames);
        public double FitPixelsPerFrame => Math.Max(1, width - 2 * Margin) / length;

        /// <summary>0: everything is visible, 1: largest zoom</summary>
        public double Zoom => FitPixelsPerFrame >= MaximumPixelsPerFrame
            ? 0
            : Math.Log(PixelsPerFrame / FitPixelsPerFrame) / Math.Log(MaximumPixelsPerFrame / FitPixelsPerFrame);

        public event Action? Changed;

        public double ToX(double frame) => (frame - Start) * PixelsPerFrame + Margin;
        public double ToFrame(double x) => (x - Margin) / PixelsPerFrame + Start;

        /// <summary>Frames in a distance of pixels</summary>
        public int ToLength(double distance) => (int)Math.Round(distance / PixelsPerFrame);

        /// <returns>The nearest of the targets, or the frame itself when none is close</returns>
        public int Snap(int frame, IEnumerable<int> targets)
        {
            var nearest = targets.DefaultIfEmpty(frame).MinBy(x => Math.Abs(x - frame));
            return Math.Abs(nearest - frame) * PixelsPerFrame <= SnapDistance ? nearest : frame;
        }

        public void Resize(double newWidth, int newLength)
        {
            if (newWidth == width && newLength == length) return;
            var wasFit = PixelsPerFrame <= FitPixelsPerFrame * 1.001;
            width = newWidth;
            length = newLength;
            Set(wasFit ? FitPixelsPerFrame : PixelsPerFrame, Start);
        }

        public void SetZoom(double zoom, double centerX)
        {
            var maximum = Math.Max(MaximumPixelsPerFrame, FitPixelsPerFrame);
            ZoomTo(FitPixelsPerFrame * Math.Pow(maximum / FitPixelsPerFrame, Math.Clamp(zoom, 0, 1)), centerX);
        }

        /// <summary>The frame at the position stays where it is.</summary>
        public void ZoomTo(double pixelsPerFrame, double centerX)
        {
            var frame = ToFrame(centerX);
            pixelsPerFrame = Math.Clamp(pixelsPerFrame, FitPixelsPerFrame, Math.Max(MaximumPixelsPerFrame, FitPixelsPerFrame));
            Set(pixelsPerFrame, frame - (centerX - Margin) / pixelsPerFrame);
        }

        public void ScrollTo(double start) => Set(PixelsPerFrame, start);

        public void ScrollIntoView(int frame)
        {
            if (frame < Start) ScrollTo(frame);
            else if (frame > Start + VisibleFrames) ScrollTo(frame - VisibleFrames * 0.1);
        }

        private void Set(double pixelsPerFrame, double start)
        {
            PixelsPerFrame = Math.Max(pixelsPerFrame, FitPixelsPerFrame);
            Start = Math.Clamp(start, 0, MaximumStart);
            Changed?.Invoke();
        }
    }
}
