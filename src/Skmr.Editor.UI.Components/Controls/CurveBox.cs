using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System;

namespace Skmr.Editor.UI.Components.Controls
{
    /// <summary>
    /// A Bezier curve from (0, 0) at the bottom left to (1, 1) at the top right, its two handles can be dragged.
    /// </summary>
    public class CurveBox : Control
    {
        private const double HandleRadius = 5;
        private const double GrabDistance = 14;
        private const double SnapDistance = 5;
        private const double Space = 10;

        private static readonly Cursor handCursor = new(StandardCursorType.Hand);

        private bool? draggedFirst;
        private Vector grabbed;
        private bool isChanged;

        public Point First { get; private set; } = new(0, 0);
        public Point Second { get; private set; } = new(1, 1);

        /// <summary>Stays at 0 and jumps at the end, there are no handles then</summary>
        public bool IsStep { get; private set; }

        /// <summary>The lowest and highest place of the handles, everything between is visible</summary>
        public double MinimumY { get; init; } = 0;
        public double MaximumY { get; init; } = 1;

        /// <summary>A handle was moved, possibly many times during a single edit</summary>
        public event Action? ValueChanged;

        /// <summary>The edit is finished</summary>
        public event Action? Completed;

        public void Show(Point first, Point second, bool isStep = false)
        {
            if (First == first && Second == second && IsStep == isStep) return;
            (First, Second, IsStep) = (first, second, isStep);
            InvalidateVisual();
        }

        #region Drawing

        private Rect Inner => new Rect(Bounds.Size).Deflate(Space);

        private Point ToScreen(Point value) => ToScreen(value, Inner, MinimumY, MaximumY);

        private static Point ToScreen(Point value, Rect area, double minimum, double maximum)
            => new(area.Left + value.X * area.Width, area.Bottom - (value.Y - minimum) / (maximum - minimum) * area.Height);

        /// <summary>The same curve for an icon or a timeline.</summary>
        /// <param name="isFalling">From the top left to the bottom right</param>
        public static Geometry CreateGeometry(Rect area, Point first, Point second, bool isStep = false, double minimum = 0, double maximum = 1, bool isFalling = false)
        {
            Point Convert(double x, double y) => ToScreen(new Point(x, isFalling ? 1 - y : y), area, minimum, maximum);
            var geometry = new StreamGeometry();
            using var g = geometry.Open();
            g.BeginFigure(Convert(0, 0), false);
            if (isStep)
            {
                g.LineTo(Convert(1, 0));
                g.LineTo(Convert(1, 1));
            }
            else g.CubicBezierTo(Convert(first.X, first.Y), Convert(second.X, second.Y), Convert(1, 1));
            g.EndFigure(false);
            return geometry;
        }

        public override void Render(DrawingContext context)
        {
            // Also makes the empty parts react to the mouse
            context.FillRectangle(Palette.Track, new Rect(Bounds.Size), 3);
            var (start, end) = (ToScreen(new Point(0, 0)), ToScreen(new Point(1, 1)));
            var line = new Pen(Palette.WithAlpha(40));
            context.DrawRectangle(null, line, new Rect(start, end));
            for (int i = 1; i < 4; i++)
            {
                var x = start.X + (end.X - start.X) * i / 4;
                context.DrawLine(line, new Point(x, start.Y), new Point(x, end.Y));
            }

            if (!IsStep)
            {
                var pen = new Pen(Palette.DimText);
                context.DrawLine(pen, start, ToScreen(First));
                context.DrawLine(pen, end, ToScreen(Second));
            }
            using (context.PushClip(new Rect(Bounds.Size)))
            {
                context.DrawGeometry(null, new Pen(Palette.Accent, 2), CreateGeometry(Inner, First, Second, IsStep, MinimumY, MaximumY));
            }
            foreach (var point in new[] { start, end }) context.DrawEllipse(Palette.DimText, null, point, 3, 3);
            if (IsStep) return;
            foreach (var point in new[] { First, Second }) context.DrawEllipse(Palette.Text, null, ToScreen(point), HandleRadius, HandleRadius);
        }

        #endregion

        #region Mouse

        /// <returns>Whether it is the first one, null if there is none</returns>
        private bool? FindHandle(Point position)
        {
            if (IsStep) return null;
            var first = Point.Distance(position, ToScreen(First));
            var second = Point.Distance(position, ToScreen(Second));
            return Math.Min(first, second) > GrabDistance ? null : first < second;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var position = e.GetPosition(this);
            draggedFirst = FindHandle(position);
            if (draggedFirst is not bool isFirst) return;
            grabbed = ToScreen(isFirst ? First : Second) - position;
            isChanged = false;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var position = e.GetPosition(this);
            if (draggedFirst is not bool isFirst)
            {
                Cursor = FindHandle(position) is null ? null : handCursor;
                return;
            }

            position += grabbed;
            var area = Inner;
            var x = Math.Clamp((position.X - area.Left) / Math.Max(1, area.Width), 0, 1);
            var y = Math.Clamp(MinimumY + (area.Bottom - position.Y) / Math.Max(1, area.Height) * (MaximumY - MinimumY), MinimumY, MaximumY);
            // A flat beginning or end is needed most of the time, and hard to hit
            foreach (var flat in new[] { 0.0, 1.0 })
            {
                if (Math.Abs(ToScreen(new Point(0, flat)).Y - position.Y) < SnapDistance) y = flat;
            }

            var value = new Point(Math.Round(x, 3), Math.Round(y, 3));
            if (value == (isFirst ? First : Second)) return;
            if (isFirst) First = value;
            else Second = value;
            isChanged = true;
            InvalidateVisual();
            ValueChanged?.Invoke();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            CompleteDrag();
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            CompleteDrag();
        }

        private void CompleteDrag()
        {
            if (draggedFirst is null) return;
            draggedFirst = null;
            if (isChanged) Completed?.Invoke();
        }

        #endregion
    }
}
