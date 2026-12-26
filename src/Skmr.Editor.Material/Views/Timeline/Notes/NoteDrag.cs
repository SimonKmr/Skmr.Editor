using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components.Timeline;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.Views.Timeline.Notes
{
    /// <summary>What markers and segments snap to: the playhead, both ends of the file and all others. Not while shift is pressed.</summary>
    internal class NoteSnapping
    {
        private readonly ITimeline timeline;
        private readonly int[] targets;
        private TimelineScale? scale;
        private int? snapped;

        /// <param name="except">The one that is moved</param>
        public NoteSnapping(NotesViewModel vm, ITimeline timeline, TimeNote? except)
        {
            this.timeline = timeline;
            targets =
            [
                0, timeline.Length, timeline.Position,
                .. vm.Opened.Times.Where(x => !ReferenceEquals(x, except)).SelectMany(x => x.End is TimeSpan end ? new[] { x.Start, end } : [x.Start])
                    .Select(x => (int)Math.Round(x.TotalSeconds * timeline.PositionsPerSecond)),
            ];
        }

        public int Snap(TimelinePointer pointer, int position)
        {
            scale = pointer.Scale;
            var result = pointer.IsShift ? position : scale.Snap(position, targets);
            snapped = !pointer.IsShift && targets.Contains(result) ? result : null;
            return Math.Clamp(result, 0, timeline.Length);
        }

        public void Draw(DrawingContext context)
        {
            if (scale is null || snapped is not int position) return;
            var x = Math.Round(scale.ToX(position)) + 0.5;
            context.DrawLine(new Pen(Palette.Snap), new Point(x, 0), new Point(x, 10000));
        }
    }

    /// <summary>Moves a marker or a segment, or trims it. The picture at the changed place is shown meanwhile.</summary>
    internal class NoteDrag : ITimelineDrag
    {
        private readonly NotesViewModel vm;
        private readonly ITimeline timeline;
        private readonly TimeNote original;
        private readonly NotePart part;
        private readonly double pressed;
        private readonly int start, end;
        private readonly NoteSnapping snapping;
        private TimeNote note;
        private bool isMoved;
        private int shown;

        public int? ShownPosition => isMoved ? shown : null;

        public NoteDrag(NotesViewModel vm, ITimeline timeline, TimeNote note, NotePart part, TimelinePointer pointer)
        {
            (this.vm, this.timeline, this.part) = (vm, timeline, part);
            this.note = original = note;
            pressed = pointer.Point.X;
            start = ToPosition(note.Start);
            end = note.End is TimeSpan last ? ToPosition(last) : start;
            snapping = new(vm, timeline, note);
        }

        private int ToPosition(TimeSpan time) => (int)Math.Round(time.TotalSeconds * timeline.PositionsPerSecond);
        private TimeSpan ToTime(int position) => TimeSpan.FromSeconds(position / (double)timeline.PositionsPerSecond);

        public void Move(TimelinePointer pointer)
        {
            var distance = pointer.Point.X - pressed;
            isMoved |= Math.Abs(distance) >= TimelineScale.DragThreshold;
            if (!isMoved || !vm.CanEdit) return;

            var offset = pointer.Scale.ToLength(distance);
            var (first, last) = (start, end);
            switch (part)
            {
                case NotePart.Start:
                    shown = first = Math.Max(0, Math.Min(snapping.Snap(pointer, start + offset), end - 1));
                    break;

                case NotePart.End:
                    shown = last = Math.Max(snapping.Snap(pointer, end + offset), start + 1);
                    break;

                default:
                    // The closer end snaps
                    var target = start + offset;
                    var byStart = snapping.Snap(pointer, target);
                    var byEnd = snapping.Snap(pointer, target + end - start) - (end - start);
                    first = byStart == target || byEnd != target && Math.Abs(byEnd - target) < Math.Abs(byStart - target) ? byEnd : byStart;
                    if (first == byStart) snapping.Snap(pointer, target);
                    shown = first = Math.Clamp(first, 0, Math.Max(0, timeline.Length - (end - start)));
                    last = first + end - start;
                    break;
            }
            note = vm.Change(note, original with
            {
                Start = first == start ? original.Start : ToTime(first),
                End = !original.IsSegment || last == end ? original.End : ToTime(last),
            });
            if (part != NotePart.Whole || !original.IsSegment) timeline.GoTo(shown);
        }

        public void Complete(KeyModifiers modifiers)
        {
            if (!isMoved && !original.IsSegment) vm.GoTo(note);
            Cancel();
        }

        public void Cancel()
        {
            if (isMoved) vm.Commit();
        }

        public void Draw(DrawingContext context)
        {
            if (isMoved) snapping.Draw(context);
        }
    }

    /// <summary>Draws a new segment. Without moving the mouse it only moves the playhead.</summary>
    internal class NewSegmentDrag : ITimelineDrag
    {
        private readonly NotesViewModel vm;
        private readonly ITimeline timeline;
        private readonly double pressed;
        private readonly Rect area;
        private readonly NoteSnapping snapping;
        private readonly string? path;
        private readonly int first;
        private int last;
        private bool isMoved;
        private TimelineScale scale;

        public int? ShownPosition => isMoved ? last : null;

        /// <param name="area">Relative to the first row</param>
        public NewSegmentDrag(NotesViewModel vm, ITimeline timeline, TimelinePointer pointer, Rect area)
        {
            (this.vm, this.timeline, this.area) = (vm, timeline, area);
            path = vm.Path;
            pressed = pointer.Point.X;
            scale = pointer.Scale;
            snapping = new(vm, timeline, null);
            first = last = snapping.Snap(pointer, pointer.Position);
            timeline.GoTo(pointer.Position);
        }

        public void Move(TimelinePointer pointer)
        {
            isMoved |= Math.Abs(pointer.Point.X - pressed) >= TimelineScale.DragThreshold;
            if (!isMoved) return;
            scale = pointer.Scale;
            last = snapping.Snap(pointer, pointer.Position);
            timeline.GoTo(last);
        }

        public void Complete(KeyModifiers modifiers)
        {
            if (!isMoved || first == last || vm.Path != path) return;
            TimeSpan ToTime(int position) => TimeSpan.FromSeconds(position / (double)timeline.PositionsPerSecond);
            vm.AddSegment(ToTime(Math.Min(first, last)), ToTime(Math.Max(first, last)));
        }

        public void Cancel() { }

        public void Draw(DrawingContext context)
        {
            if (!isMoved) return;
            var (left, right) = (scale.ToX(Math.Min(first, last)), scale.ToX(Math.Max(first, last)));
            SegmentRow.DrawNew(context, new Rect(left, area.Top, right - left, area.Height));
            snapping.Draw(context);
        }
    }
}
