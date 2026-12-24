using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Composition
{
    /// <summary>
    /// Changes the order of the layers by dragging and shows where the layer will be inserted.
    /// Lies above the names and the tracks, which both forward their mouse input.
    /// </summary>
    internal class LayerOrder : Control
    {
        public const double DragThreshold = 5;

        private readonly MainViewModel vm;
        private readonly Func<IReadOnlyList<ITimelineRow>> getRows;
        private Layer? dragged;
        private int target;
        private bool isUnchanged = true;
        private TopLevel? topLevel;

        private const double ScrollStep = 8;
        private readonly DispatcherTimer scrollTimer;
        private ScrollViewer? scroll;

        // Position of the mouse in the visible area
        private double viewY;

        public bool IsDragging => dragged is not null;

        /// <param name="getRows">All rows of the timeline, also other ones than layers</param>
        public LayerOrder(MainViewModel vm, Func<IReadOnlyList<ITimelineRow>> getRows)
        {
            this.vm = vm;
            this.getRows = getRows;
            IsHitTestVisible = false;
            scrollTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, (_, _) => ScrollAtEdge());
            scrollTimer.Stop();
        }

        public void Start(Layer layer)
        {
            dragged = layer;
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

        // The layer takes the place of the one under the mouse
        private void UpdateTarget(double y)
        {
            var borders = GetBorders();
            var index = vm.Document.Project.Layers.IndexOf(dragged!);
            var hovered = Math.Clamp(borders.FindLastIndex(x => x <= y), 0, borders.Count - 2);
            target = hovered > index ? hovered + 1 : hovered;
            isUnchanged = hovered == index;
            InvalidateVisual();
        }

        // Continues as long as the mouse is at the edge
        private void ScrollAtEdge()
        {
            if (scroll is null) return;

            var step = viewY < PropertyRow.RowHeight ? -ScrollStep : viewY > scroll.Viewport.Height - PropertyRow.RowHeight ? ScrollStep : 0;
            var offset = Math.Clamp(scroll.Offset.Y + step, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
            if (offset == scroll.Offset.Y) return;

            scroll.Offset = new Vector(scroll.Offset.X, offset);
            UpdateTarget(viewY + offset);
        }

        public void Drop()
        {
            if (dragged is not Layer layer) return;
            Cancel();
            if (!isUnchanged) vm.Layers.MoveTo(layer, target);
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
            // Other keys could change the layers in the meantime
            e.Handled = true;
            if (e.Key == Key.Escape) Cancel();
        }

        // Beginning of every layer and the end of the last one
        private List<double> GetBorders()
        {
            var result = new List<double>();
            double y = 0, end = 0;
            foreach (var row in getRows())
            {
                if (row is LayerRow) result.Add(y);
                y += row.Height;
                if (row is LayerRow or KeyframeRow) end = y;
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
