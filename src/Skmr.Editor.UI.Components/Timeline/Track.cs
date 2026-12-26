using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System;
using System.Linq;

namespace Skmr.Editor.UI.Components.Timeline
{
    /// <summary>
    /// Draws the content of all rows and passes the mouse to them.
    /// </summary>
    internal class Track : Panel
    {
        private readonly ITimeline timeline;
        private readonly TimelineScale scale;

        // Drawing all rows takes much longer than what moves above them
        private readonly Layer rows, front;

        private ITimelineDrag? drag;
        private TimelineHover? hover;
        private bool isPressed;

        // The rows were scrolled, it is unknown what is below the mouse until it moves
        private bool isScrolled;
        private StandardCursorType? cursorType;
        private Point mouse;
        private KeyModifiers modifiers;

        public Track(ITimeline timeline, TimelineScale scale)
        {
            this.timeline = timeline;
            this.scale = scale;
            HoverWindow = new HoverWindow(this);
            ClipToBounds = true;
            // Also makes the empty area react to the mouse
            Background = Palette.Track;
            Focusable = true;
            rows = new Layer(DrawRows) { IsHitTestVisible = false };
            front = new Layer(DrawFront) { IsHitTestVisible = false };
            Children.AddRange([rows, front]);
        }

        /// <summary>Has to be added to a panel</summary>
        public HoverWindow HoverWindow { get; }

        /// <param name="isOnlyPosition">Nothing except the playhead changed</param>
        public void Update(bool isOnlyPosition)
        {
            if (isOnlyPosition && !timeline.Rows.Any(x => x.FollowsPlayhead)) front.InvalidateVisual();
            else
            {
                InvalidateMeasure();
                Redraw();
            }
            // What is below the mouse can be something else now
            UpdateHover();
            if (IsPointerOver && drag is null) UpdateCursor();
        }

        /// <summary>Draws the rows again and everything above them.</summary>
        public void Redraw()
        {
            rows.InvalidateVisual();
            front.InvalidateVisual();
        }

        // Rows can show what is dragged, but never the playhead that follows the mouse
        private void RedrawDrag()
        {
            if (drag is PositionDrag) front.InvalidateVisual();
            else Redraw();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (var layer in Children) layer.Measure(availableSize);
            return new(0, timeline.Rows.Sum(x => x.Height));
        }

        private void DrawRows(DrawingContext context)
        {
            var linePen = new Pen(Palette.Border);
            double y = 0;
            foreach (var row in timeline.Rows)
            {
                row.Draw(context, new Rect(0, y, Bounds.Width, row.Height), scale);
                y += row.Height;
                context.DrawLine(linePen, new Point(0, y - 0.5), new Point(Bounds.Width, y - 0.5));
            }

            // Everything after the end
            var end = scale.ToX(timeline.Length);
            if (end < Bounds.Width) context.FillRectangle(Palette.WithAlpha(12), new Rect(end, 0, Bounds.Width - end, Bounds.Height));
        }

        private void DrawFront(DrawingContext context)
        {
            var playhead = Math.Round(scale.ToX(timeline.Position)) + 0.5;
            context.DrawLine(new Pen(Palette.Accent), new Point(playhead, 0), new Point(playhead, Bounds.Height));

            if (hover is not null)
            {
                var x = Math.Round(mouse.X) + 0.5;
                context.DrawLine(new Pen(Palette.WithAlpha(180), 1, new DashStyle([3, 3], 0)), new Point(x, 0), new Point(x, Bounds.Height));
                hover.Draw?.Invoke(context);
            }
            drag?.Draw(context);
            if (drag?.ShownPosition is int position) DrawPosition(context, position);
        }

        /// <summary>A part of the picture that is kept until it changes</summary>
        private class Layer(Action<DrawingContext> draw) : Control
        {
            public override void Render(DrawingContext context) => draw(context);
        }

        private void DrawPosition(DrawingContext context, int position)
        {
            var text = Ruler.CreateText(timeline.Format(position), Palette.Text);
            var point = new Point(
                Math.Min(mouse.X + 12, Bounds.Width - text.Width - 6),
                mouse.Y > 24 ? mouse.Y - 20 : mouse.Y + 16);
            context.FillRectangle(Palette.Item, new Rect(point, new Size(text.Width, text.Height)).Inflate(new Thickness(5, 2)), 3);
            context.DrawText(text, point);
        }

        #region Mouse

        /// <summary>The row under the mouse, null in the empty area below them</summary>
        private (ITimelineRow? Row, TimelinePointer Pointer) Find(PointerEventArgs e)
            => Find(e.GetPosition(this), e.KeyModifiers, e is PointerPressedEventArgs pressed ? pressed.ClickCount : 0);

        private (ITimelineRow? Row, TimelinePointer Pointer) Find(Point point, KeyModifiers modifiers, int clicks = 0)
        {
            var y = point.Y;
            var row = y < 0 ? null : timeline.Rows.FirstOrDefault(x =>
            {
                if (y < x.Height) return true;
                y -= x.Height;
                return false;
            });
            return (row, new TimelinePointer(point, new Point(point.X, y), scale, modifiers, clicks));
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);

            // Completes the input of a number
            Focus();

            var (row, pointer) = Find(e);
            var properties = e.GetCurrentPoint(this).Properties;
            mouse = pointer.Point;
            isPressed = true;
            UpdateHover();

            if (properties.IsRightButtonPressed)
            {
                (row?.CreateMenu(pointer) ?? timeline.CreateMenu(pointer))?.Open(this);
                e.Handled = true;
                return;
            }
            if (!properties.IsLeftButtonPressed) return;

            e.Pointer.Capture(this);
            e.Handled = true;
            drag = row?.Press(pointer) ?? timeline.Press(pointer);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var (_, pointer) = Find(e);
            (mouse, modifiers) = (pointer.Point, e.KeyModifiers);

            // The release can happen in a menu
            var properties = e.GetCurrentPoint(this).Properties;
            isScrolled = false;
            isPressed = properties.IsLeftButtonPressed || properties.IsRightButtonPressed || properties.IsMiddleButtonPressed;
            UpdateHover();
            if (drag is null)
            {
                UpdateCursor();
                return;
            }
            drag.Move(pointer);
            RedrawDrag();
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            UpdateHover();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            SetHover(null);
        }

        /// <summary>Asks again what is below the mouse.</summary>
        public void UpdateHover()
        {
            if (!IsPointerOver || isPressed || isScrolled || drag is not null)
            {
                SetHover(null);
                return;
            }
            var (row, pointer) = Find(mouse, modifiers);
            SetHover(row?.Hover(pointer) ?? timeline.Hover(pointer));
        }

        private void SetHover(TimelineHover? value)
        {
            if (hover is null && value is null) return;
            hover = value;
            if (hover is null) HoverWindow.Hide();
            else HoverWindow.Show(hover.Content, mouse.X);
            front.InvalidateVisual();
        }

        private void UpdateCursor()
        {
            var (row, pointer) = Find(mouse, modifiers);
            var type = row?.GetCursor(pointer) ?? timeline.GetCursor(pointer);
            if (type == cursorType) return;
            cursorType = type;
            Cursor = type is { } value ? new Cursor(value) : Cursor.Default;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            End(x => x.Complete(e.KeyModifiers));
            // The menu of the right button is open now
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            isPressed = false;
            UpdateHover();
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            End(x => x.Cancel());
        }

        /// <param name="outside">null if the mouse is somewhere else</param>
        public void MoveFromOutside(ITimelineDrag? outside, PointerEventArgs e)
        {
            var (_, pointer) = Find(e);
            mouse = pointer.Point;
            drag = outside;
            UpdateHover();
            drag?.Move(pointer);
            Redraw();
        }

        public void CancelFromOutside()
        {
            drag = null;
            Redraw();
        }

        private void End(Action<ITimelineDrag> action)
        {
            if (drag is not ITimelineDrag ended) return;
            drag = null;
            action(ended);
            Redraw();
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            // Some systems turn the wheel sideways while shift or alt is pressed
            var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            if ((e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Control)) != 0)
            {
                scale.ZoomTo(scale.PixelsPerFrame * Math.Pow(1.25, delta), e.GetPosition(this).X);
                e.Handled = true;
            }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                scale.ScrollTo(scale.Start - delta * 60 / scale.PixelsPerFrame);
                e.Handled = true;
            }
            else
            {
                isScrolled = true;
                UpdateHover();
            }
            base.OnPointerWheelChanged(e);
        }

        #endregion
    }
}
