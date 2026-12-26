using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Timeline.Composition;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Views.Timeline.Clips
{
    /// <summary>Moves a clip, also to another track, or trims it.</summary>
    internal class ClipDrag : ITimelineDrag
    {
        private readonly MainViewModel vm;
        private readonly Project project;
        private readonly Layer clip;
        private readonly LayerPart part;
        private readonly Point pressed;
        private readonly VideoTrack originalTrack;
        private readonly int originalStart;
        private readonly int originalEnd;
        private readonly IReadOnlyDictionary<Layer, ClipsViewModel.ClipPosition> origin;
        private readonly IReadOnlySet<Layer> edited;
        private readonly RippleTrim? ripple;

        // Of the trimmed clip itself, they stay at their place
        private readonly int[] markers;
        private TimelineScale scale;
        private int? snapped;
        private bool isMoved;

        // Undo replaced the clip, or it was deleted
        private bool IsValid => vm.Document.Project == project && project.Main.Layers.Contains(clip);

        public int? ShownPosition => !isMoved ? null : part == LayerPart.End || ripple is not null ? clip.End : clip.Start;

        public ClipDrag(MainViewModel vm, Layer clip, LayerPart part, TimelinePointer pointer)
        {
            this.vm = vm;
            project = vm.Document.Project;
            this.clip = clip;
            this.part = part;
            pressed = pointer.Point;
            scale = pointer.Scale;
            (originalTrack, originalStart, originalEnd) = (clip.Track!, clip.Start, clip.End);
            edited = part == LayerPart.Whole ? vm.Clips.GetEdited(clip) : vm.Clips.GetTrimmed(clip, part == LayerPart.Start);
            origin = vm.Clips.GetArrangement();
            markers = part == LayerPart.Whole ? [] : [.. vm.Clips.GetMarkers(clip, isAll: true).Select(x => x.Frame)];
            if (part != LayerPart.Whole && vm.Clips.IsRippling) ripple = vm.Clips.CreateRippleTrim(clip, part == LayerPart.Start);
        }

        public void Move(TimelinePointer pointer)
        {
            if (!IsValid) return;
            var distance = pointer.Point - pressed;
            isMoved |= Math.Max(Math.Abs(distance.X), part == LayerPart.Whole ? Math.Abs(distance.Y) : 0) >= TimelineScale.DragThreshold;
            if (!isMoved) return;

            scale = pointer.Scale;
            var offset = scale.ToLength(distance.X);
            // Shift does the opposite for a moment
            if (ripple is not null)
            {
                var original = part == LayerPart.Start ? originalStart : originalEnd;
                int[] staying = vm.Clips.IsSnapping != pointer.IsShift ? [.. ripple.SnapFrames, .. markers, vm.Playback.CurrentFrame] : [];
                vm.Clips.Trim(ripple, scale.Snap(original + offset, staying));
                // The beginning of the clip does not move
                snapped = part == LayerPart.End && staying.Contains(clip.End) ? clip.End : null;
                return;
            }
            var targets = vm.Clips.IsSnapping != pointer.IsShift ? [.. vm.Clips.GetSnapFrames(edited), .. markers] : (int[])[];
            switch (part)
            {
                case LayerPart.Whole:
                    var start = Snap(scale, targets, originalStart + offset, originalEnd - originalStart);
                    vm.Clips.Move(clip, FindTrack(pointer), start, origin);
                    snapped = FindSnapped(targets, clip);
                    break;

                case LayerPart.Start:
                    vm.Clips.Trim(clip, start: scale.Snap(originalStart + offset, targets), trimmed: edited);
                    snapped = targets.Contains(clip.Start) ? clip.Start : null;
                    break;

                case LayerPart.End:
                    vm.Clips.Trim(clip, end: scale.Snap(originalEnd + offset, targets), trimmed: edited);
                    snapped = targets.Contains(clip.End) ? clip.End : null;
                    break;
            }
        }

        /// <summary>Either of both ends, the closer one</summary>
        public static int Snap(TimelineScale scale, IReadOnlyCollection<int> targets, int start, int length)
        {
            if (targets.Contains(start)) return start;
            var first = scale.Snap(start, targets);
            var last = scale.Snap(start + length, targets) - length;
            return first == start || last != start && Math.Abs(last - start) < Math.Abs(first - start) ? last : first;
        }

        public static int? FindSnapped(IReadOnlyCollection<int> targets, Layer clip)
            => targets.Contains(clip.Start) ? clip.Start : targets.Contains(clip.End) ? clip.End : null;

        // Above and below the tracks the outer ones are used
        private VideoTrack FindTrack(TimelinePointer pointer)
        {
            var y = pointer.Point.Y;
            VideoTrack? result = null;
            foreach (var track in vm.Clips.Tracks)
            {
                result = track;
                y -= TrackRow.GetHeight(track);
                if (y < 0) break;
            }
            return (result is null ? null : vm.Clips.FindSuitable(result, clip)) ?? originalTrack;
        }

        public void Complete(KeyModifiers modifiers)
        {
            // Several clips stay selected only to move them
            if (!isMoved && IsValid) vm.Clips.SelectOnly(clip);
            Cancel();
        }

        public void Cancel()
        {
            if (isMoved && IsValid) vm.Clips.CompleteEdit();
        }

        public void Draw(DrawingContext context)
        {
            if (isMoved && snapped is int frame) ClipTimeline.DrawSnapLine(context, scale, frame);
        }
    }

    /// <summary>Something from the explorer that is dragged to a track</summary>
    internal class NewClipDrag(MainViewModel vm, ClipTimeline timeline, Layer clip) : ITimelineDrag
    {
        private readonly Project project = vm.Document.Project;
        private TimelineScale? scale;
        private VideoTrack? track;
        private int? snapped;

        public int? ShownPosition => clip.Start;

        public void Move(TimelinePointer pointer)
        {
            // Undo replaced the tracks
            if (vm.Document.Project != project) return;
            scale = pointer.Scale;
            vm.Clips.UpdateLength(clip);
            var hovered = timeline.FindTrack(pointer.Point.Y);
            track = hovered is null ? null : vm.Clips.FindSuitable(hovered, clip);
            var length = clip.End - clip.Start;
            var targets = vm.Clips.IsSnapping != pointer.IsShift ? vm.Clips.GetSnapFrames(null).ToArray() : [];
            var start = Math.Max(0, ClipDrag.Snap(scale, targets, pointer.Position, length));
            clip.Shift((track is null ? start : vm.Clips.FindFree(track, start, length, canFade: true)) - clip.Start);
            snapped = ClipDrag.FindSnapped(targets, clip);
        }

        public void Complete(KeyModifiers modifiers)
        {
            if (vm.Document.Project != project) return;
            vm.Clips.UpdateLength(clip);
            vm.Clips.Insert(clip, track, clip.Start);
        }

        public void Cancel() { }

        public void Draw(DrawingContext context)
        {
            if (scale is null || vm.Document.Project != project) return;
            TrackRow.DrawNewClip(context, vm.Clips, clip, timeline.GetArea(track), scale);
            if (vm.Clips.CreateSound(clip) is Layer sound) TrackRow.DrawNewClip(context, vm.Clips, sound, timeline.GetArea(vm.Clips.FindSoundTrack(sound, track)), scale);
            if (snapped is int frame) ClipTimeline.DrawSnapLine(context, scale, frame);
        }
    }
}
