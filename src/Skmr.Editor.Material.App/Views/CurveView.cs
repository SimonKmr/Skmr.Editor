using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.Views.Timeline.Notes;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.Material.App.Views
{
    /// <summary>A value over the whole length of a video, and the segments of the user</summary>
    public class CurveView : Control
    {
        private const double SegmentHeight = 3;
        private bool isPressed;

        /// <summary>From 0 to 1 and the same distance between all of them, null if it is not known</summary>
        public IReadOnlyList<float?> Values { get; private set; } = [];
        private IReadOnlyList<TimeNote> times = [];
        private TimeSpan duration;
        private double? position;

        public IBrush Line { get; init; } = Palette.SoundAccent;
        public bool IsFilled { get; init; }

        /// <summary>The user clicked somewhere, from 0 to 1</summary>
        public Action<double>? GoTo { get; init; }

        /// <param name="times">Only the segments are shown</param>
        /// <param name="position">Of the playhead from 0 to 1, null for none</param>
        public void Show(IReadOnlyList<float?> values, IReadOnlyList<TimeNote>? times = null, TimeSpan duration = default, double? position = null)
        {
            (Values, this.times, this.duration, this.position) = (values, times ?? [], duration, position);
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var size = Bounds.Size;
            context.FillRectangle(Palette.Track, new Rect(size));
            using var clip = context.PushClip(new Rect(size));

            var (top, height) = (SegmentHeight + 2, size.Height - SegmentHeight - 4);
            var start = 0;
            for (int i = 0; i <= Values.Count; i++)
            {
                // One line for every part without unknown values
                if (i < Values.Count && Values[i] is not null) continue;
                if (i - start > 1) DrawLine(start, i);
                start = i + 1;
            }
            if (duration > TimeSpan.Zero)
            {
                foreach (var note in times)
                {
                    if (note.End is not TimeSpan end) continue;
                    var x = note.Start / duration * size.Width;
                    context.FillRectangle(NoteColors.Get(note.Color), new Rect(x, 0, Math.Max(2, end / duration * size.Width - x), SegmentHeight));
                }
            }
            if (position is double current) context.FillRectangle(Palette.Accent, new Rect(Math.Clamp(current * size.Width - 1, 0, Math.Max(0, size.Width - 2)), 0, 2, size.Height));

            void DrawLine(int first, int end)
            {
                Point GetPoint(int index) => new(index / (double)Math.Max(1, Values.Count - 1) * size.Width, top + (1 - Math.Clamp(Values[index]!.Value, 0, 1)) * height);
                StreamGeometry Create(bool isArea)
                {
                    var geometry = new StreamGeometry();
                    using var g = geometry.Open();
                    g.BeginFigure(isArea ? new(GetPoint(first).X, top + height) : GetPoint(first), isArea);
                    for (int i = isArea ? first : first + 1; i < end; i++) g.LineTo(GetPoint(i));
                    if (isArea) g.LineTo(new(GetPoint(end - 1).X, top + height));
                    g.EndFigure(isArea);
                    return geometry;
                }
                if (IsFilled)
                {
                    using (context.PushOpacity(0.24)) context.DrawGeometry(Line, null, Create(true));
                }
                context.DrawGeometry(null, new Pen(Line, 1.2, lineJoin: PenLineJoin.Round), Create(false));
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (GoTo is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            isPressed = true;
            e.Pointer.Capture(this);
            Move(e);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (isPressed) Move(e);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            isPressed = false;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            isPressed = false;
        }

        private void Move(PointerEventArgs e) => GoTo?.Invoke(Math.Clamp(e.GetPosition(this).X / Math.Max(1, Bounds.Width), 0, 1));
    }
}
