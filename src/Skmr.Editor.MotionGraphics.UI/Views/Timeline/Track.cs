using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline
{
    /// <summary>
    /// Shows the layers and keyframes and edits them with the mouse.
    /// </summary>
    internal class Track : Control
    {
        public const double RowHeight = PropertyRow.RowHeight;

        private const double KeyframeRadius = 5.5;
        private const double EdgeWidth = 6;
        private const double DragThreshold = 3;
        private const double SnapDistance = 8;

        private enum DragMode { None, Keyframes, Selection, Layer, LayerStart, LayerEnd, LayerOrder }

        private readonly MainViewModel vm;
        private readonly TimelineScale scale;
        private readonly LayerOrder order;
        private TimelineRow[] rows = [];

        private DragMode mode;
        private bool isMoved;
        private Point pressed;
        private Point position;

        private KeyframeModel? pressedKeyframe;
        private bool wasSelected;
        private Dictionary<KeyframeModel, int> originalFrames = [];
        private HashSet<KeyframeModel> originalSelection = [];
        private Layer? pressedLayer;
        private int originalStart;
        private int originalEnd;

        public Track(MainViewModel vm, TimelineScale scale, LayerOrder order)
        {
            this.vm = vm;
            this.scale = scale;
            this.order = order;
            ClipToBounds = true;
            Focusable = true;
        }

        public void Update()
        {
            rows = vm.Timeline.GetRows().ToArray();
            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize) => new(0, rows.Length * RowHeight);

        /// <returns>The nearest of the frames, or the frame itself when none is close</returns>
        public static int Snap(int frame, IEnumerable<int> targets, TimelineScale scale)
        {
            var nearest = targets.DefaultIfEmpty(frame).MinBy(x => Math.Abs(x - frame));
            return Math.Abs(nearest - frame) * scale.PixelsPerFrame <= SnapDistance ? nearest : frame;
        }

        #region Drawing

        public override void Render(DrawingContext context)
        {
            // Also makes the empty area react to the mouse
            context.FillRectangle(Palette.Track, new Rect(Bounds.Size));

            var linePen = new Pen(Palette.Border);
            for (int i = 0; i < rows.Length; i++)
            {
                var (layer, property) = rows[i];
                var y = i * RowHeight;

                if (layer == vm.Layers.Selected && property is null)
                {
                    context.FillRectangle(Palette.Background, new Rect(0, y, Bounds.Width, RowHeight));
                }
                context.DrawLine(linePen, new Point(0, y + RowHeight - 0.5), new Point(Bounds.Width, y + RowHeight - 0.5));

                if (property is null) DrawLayer(context, layer, y);
                else DrawKeyframes(context, property, y);
            }

            // Everything after the end of the composition
            var end = scale.ToX(vm.Document.Project.Length);
            if (end < Bounds.Width) context.FillRectangle(Palette.WithAlpha(12), new Rect(end, 0, Bounds.Width - end, Bounds.Height));

            var playhead = Math.Round(scale.ToX(vm.Playback.CurrentFrame)) + 0.5;
            context.DrawLine(new Pen(Palette.Accent), new Point(playhead, 0), new Point(playhead, Bounds.Height));

            if (mode == DragMode.Selection && isMoved)
            {
                context.DrawRectangle(Palette.WithAlpha(25), new Pen(Palette.WithAlpha(120)), new Rect(pressed, position).Normalize());
            }

            if (isMoved && GetDraggedFrame() is int frame)
            {
                var text = Ruler.CreateText($"{Ruler.FormatTime(frame, vm.Document.Project.Fps)}  ({frame})", Palette.Text);
                var point = new Point(
                    Math.Min(position.X + 12, Bounds.Width - text.Width - 6),
                    position.Y > RowHeight ? position.Y - 20 : position.Y + 16);
                context.FillRectangle(Palette.Item, new Rect(point, new Size(text.Width, text.Height)).Inflate(new Thickness(5, 2)), 3);
                context.DrawText(text, point);
            }
        }

        private int? GetDraggedFrame() => mode switch
        {
            DragMode.Keyframes => pressedKeyframe?.Frame,
            DragMode.Layer or DragMode.LayerStart => pressedLayer?.Start,
            DragMode.LayerEnd => pressedLayer?.End,
            _ => null,
        };

        private void DrawLayer(DrawingContext context, Layer layer, double y)
        {
            var bar = GetBar(layer, y);
            var brush = layer == vm.Layers.Selected ? Palette.Accent : Palette.Layer;
            using (context.PushOpacity(layer.IsVisible ? 1 : 0.35))
            {
                context.FillRectangle(brush, bar, 3);
                foreach (var frame in layer.AnimatedProperties.SelectMany(x => x.Keyframes).Select(x => x.Frame).Distinct())
                {
                    context.DrawEllipse(Palette.Track, null, new Point(scale.ToX(frame), bar.Center.Y), 2, 2);
                }
            }
        }

        private void DrawKeyframes(DrawingContext context, AnimatedProperty property, double y)
        {
            var center = y + RowHeight / 2;

            // Connects keyframes between which the value changes
            for (int i = 0; i + 1 < property.Keyframes.Count; i++)
            {
                var (a, b) = (property.Keyframes[i], property.Keyframes[i + 1]);
                if (a.Easing == Easing.Hold || a.Value.SequenceEqual(b.Value)) continue;
                context.DrawLine(new Pen(Palette.WithAlpha(45), 2), new Point(scale.ToX(a.Frame), center), new Point(scale.ToX(b.Frame), center));
            }

            foreach (var keyframe in property.Keyframes)
            {
                var x = scale.ToX(keyframe.Frame);
                if (x < -KeyframeRadius || x > Bounds.Width + KeyframeRadius) continue;
                var isSelected = vm.Keyframes.Selected.Contains(keyframe);
                context.DrawGeometry(isSelected ? Palette.Accent : Palette.Keyframe, null, CreateShape(keyframe.Easing, x, center));
            }
        }

        /// <summary>Diamond for linear, hourglass for eased and square for held values</summary>
        private static StreamGeometry CreateShape(Easing easing, double x, double y)
        {
            const double r = KeyframeRadius;
            const double s = r * 0.8;
            const double waist = 1.5;
            Point[] points = easing switch
            {
                Easing.Linear => [new(x - r, y), new(x, y - r), new(x + r, y), new(x, y + r)],
                Easing.Hold => [new(x - s, y - s), new(x + s, y - s), new(x + s, y + s), new(x - s, y + s)],
                Easing.EaseIn => [new(x - s, y - r), new(x + waist, y - waist), new(x + r, y), new(x + waist, y + waist), new(x - s, y + r)],
                Easing.EaseOut => [new(x + s, y - r), new(x - waist, y - waist), new(x - r, y), new(x - waist, y + waist), new(x + s, y + r)],
                _ => [new(x - s, y - r), new(x + s, y - r), new(x + waist, y), new(x + s, y + r), new(x - s, y + r), new(x - waist, y)],
            };

            var geometry = new StreamGeometry();
            using var g = geometry.Open();
            g.BeginFigure(points[0], true);
            foreach (var point in points.Skip(1)) g.LineTo(point);
            g.EndFigure(true);
            return geometry;
        }

        private Rect GetBar(Layer layer, double y)
        {
            var left = scale.ToX(layer.Start);
            return new Rect(left, y + 4, Math.Max(2, scale.ToX(layer.End) - left), RowHeight - 8);
        }

        #endregion

        #region Mouse

        private TimelineRow? GetRow(Point point) => point.Y < 0 ? null : rows.ElementAtOrDefault((int)(point.Y / RowHeight));

        private KeyframeModel? GetKeyframe(Point point) => GetRow(point)?.Property?.Keyframes
            .Where(x => Math.Abs(scale.ToX(x.Frame) - point.X) <= KeyframeRadius + 2)
            .MinBy(x => Math.Abs(scale.ToX(x.Frame) - point.X));

        private DragMode GetLayerMode(Point point)
        {
            if (GetRow(point) is not { Property: null } row) return DragMode.None;

            var bar = GetBar(row.Layer, 0);
            if (point.X < bar.Left - EdgeWidth / 2 || point.X > bar.Right + EdgeWidth / 2) return DragMode.None;

            // Short bars can still be moved
            var edge = Math.Min(EdgeWidth, bar.Width / 4);
            if (point.X <= bar.Left + edge) return DragMode.LayerStart;
            return point.X >= bar.Right - edge ? DragMode.LayerEnd : DragMode.Layer;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);

            // Completes the input of a number
            Focus();

            var point = e.GetCurrentPoint(this);
            pressed = position = point.Position;
            isMoved = false;

            if (GetRow(pressed) is TimelineRow row) vm.Layers.Select(row.Layer);
            pressedKeyframe = GetKeyframe(pressed);

            if (point.Properties.IsRightButtonPressed)
            {
                if (pressedKeyframe is not null && !vm.Keyframes.Selected.Contains(pressedKeyframe)) vm.Keyframes.Select([pressedKeyframe]);
                OpenMenu();
                e.Handled = true;
                return;
            }
            if (!point.Properties.IsLeftButtonPressed) return;

            e.Pointer.Capture(this);
            e.Handled = true;

            var isAdding = (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            if (pressedKeyframe is not null)
            {
                if (e.ClickCount == 2) vm.Playback.GoTo(pressedKeyframe.Frame);

                wasSelected = vm.Keyframes.Selected.Contains(pressedKeyframe);
                if (!wasSelected) vm.Keyframes.Select([pressedKeyframe], add: isAdding);
                mode = DragMode.Keyframes;
                originalFrames = vm.Keyframes.Selected.ToDictionary(x => x, x => x.Frame);
                return;
            }

            mode = GetLayerMode(pressed);
            if (mode != DragMode.None)
            {
                pressedLayer = GetRow(pressed)!.Layer;
                originalStart = pressedLayer.Start;
                originalEnd = pressedLayer.End;
                return;
            }

            mode = DragMode.Selection;
            originalSelection = isAdding ? [.. vm.Keyframes.Selected] : [];
            vm.Keyframes.Select(originalSelection.ToArray());
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            position = e.GetPosition(this);

            if (mode == DragMode.None)
            {
                var hover = GetLayerMode(position);
                Cursor = GetKeyframe(position) is not null ? new Cursor(StandardCursorType.Hand)
                    : hover is DragMode.LayerStart or DragMode.LayerEnd ? new Cursor(StandardCursorType.SizeWestEast)
                    : Cursor.Default;
                return;
            }

            var distance = position - pressed;
            if (mode == DragMode.Layer && !isMoved && Math.Abs(distance.Y) > Math.Abs(distance.X))
            {
                // Vertically the bar changes the order instead of the time
                if (Math.Abs(distance.Y) < LayerOrder.DragThreshold) return;
                mode = DragMode.LayerOrder;
                order.Start(pressedLayer!);
            }
            if (mode == DragMode.LayerOrder)
            {
                order.Move(position.Y);
                return;
            }

            isMoved |= Math.Abs(distance.X) >= DragThreshold || mode == DragMode.Selection && Math.Abs(distance.Y) >= DragThreshold;
            if (!isMoved) return;

            var offset = (int)Math.Round(distance.X / scale.PixelsPerFrame);
            var isSnapping = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

            switch (mode)
            {
                case DragMode.Keyframes:
                    if (isSnapping) offset = SnapOffset(originalFrames[pressedKeyframe!], offset, vm.Timeline.GetSnapFrames(vm.Keyframes.Selected));
                    vm.Keyframes.Move(originalFrames, offset);
                    break;

                case DragMode.Layer:
                    var layerTargets = vm.Timeline.GetSnapFrames(pressedLayer!.AnimatedProperties.SelectMany(x => x.Keyframes).ToHashSet(), true, pressedLayer).ToArray();
                    if (isSnapping)
                    {
                        // Either of both ends
                        var snapped = SnapOffset(originalStart, offset, layerTargets);
                        offset = snapped != offset ? snapped : SnapOffset(originalEnd, offset, layerTargets);
                    }
                    vm.Layers.MoveTime(pressedLayer, originalStart + offset - pressedLayer.Start);
                    break;

                case DragMode.LayerStart:
                    if (isSnapping) offset = SnapOffset(originalStart, offset, vm.Timeline.GetSnapFrames([], true, pressedLayer));
                    vm.Layers.Trim(pressedLayer!, start: originalStart + offset);
                    break;

                case DragMode.LayerEnd:
                    if (isSnapping) offset = SnapOffset(originalEnd, offset, vm.Timeline.GetSnapFrames([], true, pressedLayer));
                    vm.Layers.Trim(pressedLayer!, end: originalEnd + offset);
                    break;

                case DragMode.Selection:
                    var area = new Rect(pressed, position).Normalize();
                    vm.Keyframes.Select(originalSelection.Concat(GetKeyframes(area)).ToArray());
                    break;
            }
            InvalidateVisual();
        }

        private int SnapOffset(int frame, int offset, IEnumerable<int> targets) => Snap(frame + offset, targets, scale) - frame;

        private IEnumerable<KeyframeModel> GetKeyframes(Rect area)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                var center = (i + 0.5) * RowHeight;
                if (center < area.Top || center > area.Bottom || rows[i].Property is not AnimatedProperty property) continue;
                foreach (var keyframe in property.Keyframes)
                {
                    var x = scale.ToX(keyframe.Frame);
                    if (x >= area.Left && x <= area.Right) yield return keyframe;
                }
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);

            // Only a click without moving removes something from the selection
            if (mode == DragMode.Keyframes && !isMoved)
            {
                if (e.KeyModifiers == KeyModifiers.None) vm.Keyframes.Select([pressedKeyframe!]);
                else if (wasSelected) vm.Keyframes.ToggleSelection(pressedKeyframe!);
            }
            if (mode == DragMode.LayerOrder) order.Drop();
            CompleteDrag();
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            CompleteDrag();
        }

        private void CompleteDrag()
        {
            var completed = mode;
            if (completed == DragMode.LayerOrder) order.Cancel();
            mode = DragMode.None;
            if (isMoved)
            {
                if (completed == DragMode.Keyframes) vm.Keyframes.CompleteMove();
                else vm.Document.Commit();
            }
            isMoved = false;
            InvalidateVisual();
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
            base.OnPointerWheelChanged(e);
        }

        private void OpenMenu()
        {
            var menu = new ContextMenu();
            void Add(string text, string? gesture, bool isEnabled, Action action)
            {
                var item = new MenuItem { Header = text, IsEnabled = isEnabled };
                if (gesture is not null) item.InputGesture = KeyGesture.Parse(gesture);
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }

            var hasSelection = vm.Keyframes.Selected.Count > 0;
            var frame = Math.Clamp((int)Math.Round(scale.ToFrame(pressed.X)), 0, vm.Document.Project.Length - 1);
            if (pressedKeyframe is null && GetRow(pressed)?.Property is AnimatedProperty property)
            {
                Add("Add keyframe here", null, property.GetKeyframe(frame) is null, () => vm.Keyframes.Toggle(property, frame));
                menu.Items.Add(new Separator());
            }

            Add("Linear", null, hasSelection, () => vm.Keyframes.SetEasing(Easing.Linear));
            Add("Easy ease", "F9", hasSelection, () => vm.Keyframes.SetEasing(Easing.EaseInOut));
            Add("Ease in", null, hasSelection, () => vm.Keyframes.SetEasing(Easing.EaseIn));
            Add("Ease out", null, hasSelection, () => vm.Keyframes.SetEasing(Easing.EaseOut));
            Add("Hold", null, hasSelection, () => vm.Keyframes.SetEasing(Easing.Hold));
            menu.Items.Add(new Separator());
            Add("Copy", "Ctrl+C", hasSelection, vm.Keyframes.Copy);
            Add("Paste at playhead", "Ctrl+V", true, vm.Keyframes.Paste);
            Add("Delete", "Delete", hasSelection, vm.Keyframes.Delete);
            menu.Open(this);
        }

        #endregion
    }
}
