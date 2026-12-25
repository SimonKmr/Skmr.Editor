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

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Clips
{
    /// <summary>Selects all clips that are touched by a frame, or the one below the mouse if it does not move.</summary>
    internal class SelectionDrag : ITimelineDrag
    {
        private const double Threshold = 3;

        private readonly MainViewModel vm;
        private readonly ClipTimeline timeline;
        private readonly Project project;
        private readonly Layer[] previous;
        private readonly bool isAdding;
        private readonly Point pressed;
        private readonly Layer? clip;

        // The timeline can be scrolled or zoomed meanwhile
        private readonly double start;
        private readonly TimelineScale scale;
        private Point? mouse;

        // Undo replaced all clips, or another area was opened
        private bool IsValid => vm.Document.Project == project && vm.Compositions.IsVideo;

        public SelectionDrag(MainViewModel vm, ClipTimeline timeline, TimelinePointer pointer)
        {
            this.vm = vm;
            this.timeline = timeline;
            project = vm.Document.Project;
            previous = [.. vm.Clips.Selection];
            isAdding = pointer.IsAdding;
            pressed = pointer.Point;
            scale = pointer.Scale;
            start = scale.ToFrame(pressed.X);
            // The last one is in front
            clip = Find(new Rect(pressed, new Size(1, 1))).LastOrDefault();
        }

        public void Move(TimelinePointer pointer)
        {
            if (!IsValid) return;
            if (mouse is null && Math.Abs(pointer.Point.X - pressed.X) < Threshold && Math.Abs(pointer.Point.Y - pressed.Y) < Threshold) return;
            mouse = pointer.Point;
            Select(pointer.Point);
        }

        private Rect GetFrame(Point end) => new Rect(new Point(scale.ToX(start), pressed.Y), end).Normalize();

        private void Select(Point end)
        {
            var found = Find(GetFrame(end));
            vm.Clips.Select(isAdding ? previous.Concat(found) : found);
        }

        private IEnumerable<Layer> Find(Rect area)
        {
            foreach (var track in vm.Clips.Tracks)
            {
                var row = timeline.GetArea(track);
                if (row.Top >= area.Bottom || row.Bottom <= area.Top) continue;
                foreach (var clip in vm.Clips.GetClips(track))
                {
                    if (scale.ToX(clip.Start) < area.Right && scale.ToX(clip.End) > area.Left) yield return clip;
                }
            }
        }

        public void Complete(KeyModifiers modifiers)
        {
            if (!IsValid) return;
            // What is visible inside of the frame can have changed without the mouse
            if (mouse is Point end) Select(end);
            else if (clip is null)
            {
                if (!isAdding) vm.Clips.Select([]);
            }
            else if (!project.Main.Layers.Contains(clip)) return;
            else if (isAdding) vm.Clips.Select(clip, isAdding: true);
            else vm.Clips.Select([clip]);
        }

        public void Cancel()
        {
            if (IsValid) vm.Clips.Select(previous);
        }

        public void Draw(DrawingContext context)
        {
            if (mouse is Point end && IsValid) context.DrawRectangle(Palette.Graph, new Pen(Palette.Accent), GetFrame(end));
        }
    }
}
