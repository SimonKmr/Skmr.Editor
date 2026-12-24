using Avalonia.Input;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Composition
{
    /// <summary>Selects a keyframe and moves all selected ones.</summary>
    internal class KeyframeDrag : ITimelineDrag
    {
        private readonly MainViewModel vm;
        private readonly KeyframeModel pressed;
        private readonly bool wasSelected;
        private readonly double startX;
        private readonly Dictionary<KeyframeModel, int> originalFrames;
        private bool isMoved;

        public int? ShownPosition => isMoved ? pressed.Frame : null;

        public KeyframeDrag(MainViewModel vm, KeyframeModel pressed, TimelinePointer pointer)
        {
            this.vm = vm;
            this.pressed = pressed;
            startX = pointer.Point.X;

            wasSelected = vm.Keyframes.Selected.Contains(pressed);
            if (!wasSelected) vm.Keyframes.Select([pressed], add: pointer.IsAdding);
            originalFrames = vm.Keyframes.Selected.ToDictionary(x => x, x => x.Frame);
        }

        public void Move(TimelinePointer pointer)
        {
            var distance = pointer.Point.X - startX;
            isMoved |= Math.Abs(distance) >= TimelineScale.DragThreshold;
            if (!isMoved) return;

            var frame = originalFrames[pressed];
            var target = frame + pointer.Scale.ToLength(distance);
            if (pointer.IsShift) target = pointer.Scale.Snap(target, vm.Timeline.GetSnapFrames(vm.Keyframes.Selected));
            vm.Keyframes.Move(originalFrames, target - frame);
        }

        public void Complete(KeyModifiers modifiers)
        {
            // Only a click without moving removes something from the selection
            if (!isMoved)
            {
                if (modifiers == KeyModifiers.None) vm.Keyframes.Select([pressed]);
                else if (wasSelected) vm.Keyframes.ToggleSelection(pressed);
            }
            Cancel();
        }

        public void Cancel()
        {
            if (isMoved) vm.Keyframes.CompleteMove();
        }
    }
}
