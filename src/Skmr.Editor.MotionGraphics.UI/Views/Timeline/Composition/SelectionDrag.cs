using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Composition
{
    /// <summary>Selects all keyframes in a rectangle, also in several rows.</summary>
    internal class SelectionDrag : ITimelineDrag
    {
        private readonly MainViewModel vm;
        private readonly ITimeline timeline;
        private readonly Point pressed;
        private readonly KeyframeModel[] originalSelection;
        private Rect? area;

        public SelectionDrag(MainViewModel vm, ITimeline timeline, TimelinePointer pointer)
        {
            this.vm = vm;
            this.timeline = timeline;
            pressed = pointer.Point;
            originalSelection = pointer.IsAdding ? [.. vm.Keyframes.Selected] : [];
            vm.Keyframes.Select(originalSelection);
        }

        public void Move(TimelinePointer pointer)
        {
            var distance = pointer.Point - pressed;
            if (area is null && Math.Max(Math.Abs(distance.X), Math.Abs(distance.Y)) < TimelineScale.DragThreshold) return;

            var selected = new Rect(pressed, pointer.Point).Normalize();
            area = selected;
            vm.Keyframes.Select(originalSelection.Concat(GetKeyframes(selected, pointer.Scale)).ToArray());
        }

        private IEnumerable<KeyframeModel> GetKeyframes(Rect selected, TimelineScale scale)
        {
            double y = 0;
            foreach (var row in timeline.Rows)
            {
                var center = y + row.Height / 2;
                y += row.Height;
                if (center < selected.Top || center > selected.Bottom || row is not KeyframeRow keyframes) continue;
                foreach (var keyframe in keyframes.GetKeyframes(scale, selected.Left, selected.Right)) yield return keyframe;
            }
        }

        public void Draw(DrawingContext context)
        {
            if (area is Rect rect) context.DrawRectangle(Palette.WithAlpha(25), new Pen(Palette.WithAlpha(120)), rect);
        }

        public void Complete(KeyModifiers modifiers) { }
        public void Cancel() { }
    }
}
