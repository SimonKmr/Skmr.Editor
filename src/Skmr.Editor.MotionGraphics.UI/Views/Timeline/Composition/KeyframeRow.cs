using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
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
    /// <summary>A property of a layer with its keyframes</summary>
    internal class KeyframeRow : ITimelineRow
    {
        private const double KeyframeRadius = 5.5;

        private readonly MainViewModel vm;
        private readonly Layer layer;
        private readonly AnimatedProperty property;
        private readonly AnimatedPropertyRow header;

        public double Height => PropertyRow.RowHeight;
        public Control Header => header;

        public KeyframeRow(MainViewModel vm, Layer layer, AnimatedProperty property)
        {
            this.vm = vm;
            this.layer = layer;
            this.property = property;
            header = new AnimatedPropertyRow(vm, layer, property) { Margin = new(24, 0, 0, 0) };
        }

        public void Refresh() => header.Refresh();

        #region Drawing

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            var center = area.Center.Y;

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
                if (x < -KeyframeRadius || x > area.Width + KeyframeRadius) continue;
                var isSelected = vm.Keyframes.Selected.Contains(keyframe);
                context.DrawGeometry(isSelected ? Palette.Accent : Palette.Keyframe, null, CreateShape(keyframe.Easing, x, center));
            }
        }

        /// <summary>Diamond for linear, hourglass for eased and square for held values, circle for a curve of its own</summary>
        private static Geometry CreateShape(Easing easing, double x, double y)
        {
            const double r = KeyframeRadius;
            const double s = r * 0.8;
            const double waist = 1.5;
            if (easing.Name is null or nameof(Easing.Overshoot)) return new EllipseGeometry(new Rect(x - s, y - s, 2 * s, 2 * s));
            Point[] points = easing.Name switch
            {
                nameof(Easing.Linear) => [new(x - r, y), new(x, y - r), new(x + r, y), new(x, y + r)],
                nameof(Easing.Hold) => [new(x - s, y - s), new(x + s, y - s), new(x + s, y + s), new(x - s, y + s)],
                nameof(Easing.EaseIn) => [new(x - s, y - r), new(x + waist, y - waist), new(x + r, y), new(x + waist, y + waist), new(x - s, y + r)],
                nameof(Easing.EaseOut) => [new(x + s, y - r), new(x - waist, y - waist), new(x - r, y), new(x - waist, y + waist), new(x + s, y + r)],
                _ => [new(x - s, y - r), new(x + s, y - r), new(x + waist, y), new(x + s, y + r), new(x - s, y + r), new(x - waist, y)],
            };

            var geometry = new StreamGeometry();
            using var g = geometry.Open();
            g.BeginFigure(points[0], true);
            foreach (var point in points.Skip(1)) g.LineTo(point);
            g.EndFigure(true);
            return geometry;
        }

        #endregion

        #region Mouse

        /// <param name="left">Position in the track</param>
        public IEnumerable<KeyframeModel> GetKeyframes(TimelineScale scale, double left, double right)
            => property.Keyframes.Where(x => scale.ToX(x.Frame) >= left && scale.ToX(x.Frame) <= right);

        private KeyframeModel? GetKeyframe(TimelinePointer pointer) => property.Keyframes
            .Where(x => Math.Abs(pointer.Scale.ToX(x.Frame) - pointer.Point.X) <= KeyframeRadius + 2)
            .MinBy(x => Math.Abs(pointer.Scale.ToX(x.Frame) - pointer.Point.X));

        public StandardCursorType? GetCursor(TimelinePointer pointer) => GetKeyframe(pointer) is null ? null : StandardCursorType.Hand;

        public ITimelineDrag? Press(TimelinePointer pointer)
        {
            vm.Layers.Select(layer);
            if (GetKeyframe(pointer) is not KeyframeModel keyframe) return null;

            if (pointer.ClickCount == 2) vm.Playback.GoTo(keyframe.Frame);
            return new KeyframeDrag(vm, keyframe, pointer);
        }

        public ContextMenu CreateMenu(TimelinePointer pointer)
        {
            vm.Layers.Select(layer);
            var keyframe = GetKeyframe(pointer);
            if (keyframe is not null && !vm.Keyframes.Selected.Contains(keyframe)) vm.Keyframes.Select([keyframe]);

            var menu = CompositionTimeline.CreateMenu(vm);
            if (keyframe is null)
            {
                var frame = Math.Clamp(pointer.Position, 0, vm.Document.Project.Length - 1);
                menu.Items.Insert(0, CompositionTimeline.CreateItem("Add keyframe here", property.GetKeyframe(frame) is null, () => vm.Keyframes.Toggle(property, frame)));
                menu.Items.Insert(1, new Separator());
            }
            return menu;
        }

        #endregion
    }
}
