using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.UI.Components.Timeline
{
    /// <summary>
    /// Changes the order of rows by dragging and shows where the row will be inserted. It is the <see cref="ITimeline.Overlay"/>
    /// of a timeline and does not receive the mouse itself, but from the headers or a drag.
    /// </summary>
    public class RowOrder : Control
    {
        public const double DragThreshold = 5;

        private readonly Func<IReadOnlyList<ITimelineRow>> getRows;
        private readonly Func<ITimelineRow, bool> isItem;
        private readonly Func<ITimelineRow, bool> isPart;
        private readonly Action<int, int> move;
        private int? dragged;
        private int target;
        private bool isUnchanged = true;
        private TopLevel? topLevel;

        private const double ScrollStep = 8;
        private readonly DispatcherTimer scrollTimer;
        private ScrollViewer? scroll;

        // Position of the mouse in the visible area
        private double viewY;

        public bool IsDragging => dragged is not null;

        /// <param name="getRows">All rows of the timeline</param>
        /// <param name="isItem">Can be moved, all of them follow each other</param>
        /// <param name="isPart">Belongs to the item above it</param>
        /// <param name="move">Receives the index of the item, and of the one in front of which it is placed. Both only count items, before the change</param>
        public RowOrder(Func<IReadOnlyList<ITimelineRow>> getRows, Func<ITimelineRow, bool> isItem, Func<ITimelineRow, bool> isPart, Action<int, int> move)
        {
            (this.getRows, this.isItem, this.isPart, this.move) = (getRows, isItem, isPart, move);
            IsHitTestVisible = false;
            scrollTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, (_, _) => ScrollAtEdge());
            scrollTimer.Stop();
        }

        /// <summary>The row can be moved by dragging this control, usually its header.</summary>
        /// <param name="getIndex">Of the item, only counts items</param>
        public void Attach(Control control, Func<int> getIndex)
        {
            // Where the mouse was pressed, null if it does not move the row
            double? pressedY = null;
            control.PointerPressed += (_, e) => pressedY = e.ClickCount == 1 && e.GetCurrentPoint(control).Properties.IsLeftButtonPressed ? e.GetPosition(this).Y : null;
            control.PointerMoved += (_, e) =>
            {
                var y = e.GetPosition(this).Y;
                if (pressedY is double pressed && Math.Abs(y - pressed) >= DragThreshold)
                {
                    Start(getIndex());
                    pressedY = null;
                }
                Move(y);
            };
            control.PointerReleased += (_, _) =>
            {
                pressedY = null;
                Drop();
            };
            control.PointerCaptureLost += (_, _) =>
            {
                pressedY = null;
                Cancel();
            };
        }

        /// <param name="index">Of the item, only counts items</param>
        public void Start(int index)
        {
            dragged = index;
            isUnchanged = true;
            scroll = this.FindAncestorOfType<ScrollViewer>();
            scrollTimer.Start();
            topLevel = TopLevel.GetTopLevel(this);
            topLevel?.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        }

        /// <param name="y">Position of the mouse, relative to the first row</param>
        public void Move(double y)
        {
            if (!IsDragging) return;
            viewY = y - (scroll?.Offset.Y ?? 0);
            UpdateTarget(y);
        }

        // The row takes the place of the one under the mouse
        private void UpdateTarget(double y)
        {
            var borders = GetBorders();
            var index = dragged!.Value;
            var hovered = Math.Clamp(borders.FindLastIndex(x => x <= y), 0, borders.Count - 2);
            target = hovered > index ? hovered + 1 : hovered;
            isUnchanged = hovered == index;
            InvalidateVisual();
        }

        // Continues as long as the mouse is at the edge
        private void ScrollAtEdge()
        {
            if (scroll is null) return;

            // Something in between has to be left in a low timeline
            var edge = Math.Min(PropertyRow.RowHeight, scroll.Viewport.Height / 6);
            var step = viewY < edge ? -ScrollStep : viewY > scroll.Viewport.Height - edge ? ScrollStep : 0;
            var offset = Math.Clamp(scroll.Offset.Y + step, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
            if (offset == scroll.Offset.Y) return;

            scroll.Offset = new Vector(scroll.Offset.X, offset);
            UpdateTarget(viewY + offset);
        }

        public void Drop()
        {
            if (dragged is not int index) return;
            Cancel();
            if (!isUnchanged) move(index, target);
        }

        public void Cancel()
        {
            dragged = null;
            scrollTimer.Stop();
            topLevel?.RemoveHandler(KeyDownEvent, OnKeyDown);
            topLevel = null;
            InvalidateVisual();
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            // Other keys could change the rows in the meantime
            e.Handled = true;
            if (e.Key == Key.Escape) Cancel();
        }

        // Beginning of every item and the end of the last one
        private List<double> GetBorders()
        {
            var result = new List<double>();
            double y = 0, end = 0;
            foreach (var row in getRows())
            {
                if (isItem(row)) result.Add(y);
                y += row.Height;
                if (isItem(row) || isPart(row)) end = y;
            }
            result.Add(end);
            return result;
        }

        public override void Render(DrawingContext context)
        {
            if (!IsDragging || isUnchanged) return;

            var y = Math.Max(1, GetBorders().ElementAtOrDefault(target) - 0.5);
            context.DrawLine(new Pen(Palette.Text, 2), new Point(0, y), new Point(Bounds.Width, y));
        }
    }
}
