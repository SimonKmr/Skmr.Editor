using Avalonia.Input;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Clips
{
    /// <summary>Changes how long a clip fades in or out.</summary>
    internal class FadeDrag(MainViewModel vm, Layer clip, bool isStart, TimelinePointer pointer) : ITimelineDrag
    {
        private readonly Project project = vm.Document.Project;
        private readonly double pressed = pointer.Point.X;
        private readonly int original = GetPosition(vm, clip, isStart);
        private TimelineScale scale = pointer.Scale;
        private int? snapped;
        private bool isMoved;

        // Undo replaced the clip, or it was deleted
        private bool IsValid => vm.Document.Project == project && project.Main.Layers.Contains(clip);

        public int? ShownPosition => isMoved ? GetPosition(vm, clip, isStart) : null;

        /// <returns>The end of the clip that does not belong to the edge, where the fade is complete</returns>
        public static int GetPosition(MainViewModel vm, Layer clip, bool isStart)
        {
            var (first, last) = vm.Clips.GetFade(clip);
            return isStart ? first : last;
        }

        public void Move(TimelinePointer pointer)
        {
            if (!IsValid) return;
            var distance = pointer.Point.X - pressed;
            isMoved |= Math.Abs(distance) >= TimelineScale.DragThreshold;
            if (!isMoved) return;

            scale = pointer.Scale;
            // Shift does the opposite for a moment
            var targets = vm.Clips.IsSnapping != pointer.IsShift ? vm.Clips.GetSnapFrames(null).ToArray() : [];
            var position = scale.Snap(original + scale.ToLength(distance), targets);
            vm.Clips.SetFadeLength(clip, isStart, isStart ? position - clip.Start : clip.End - position);
            position = GetPosition(vm, clip, isStart);
            snapped = targets.Contains(position) ? position : null;
        }

        public void Complete(KeyModifiers modifiers)
        {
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
}
