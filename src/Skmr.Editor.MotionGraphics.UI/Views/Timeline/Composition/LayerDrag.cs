using Avalonia;
using Avalonia.Input;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Composition
{
    internal enum LayerPart { Whole, Start, End }

    /// <summary>Moves or trims a layer. Vertically it changes the order of the layers instead.</summary>
    internal class LayerDrag : ITimelineDrag
    {
        private readonly MainViewModel vm;
        private readonly LayerOrder order;
        private readonly Layer layer;
        private readonly LayerPart part;
        private readonly Point pressed;
        private readonly int originalStart;
        private readonly int originalEnd;
        private bool isMoved;
        private bool isOrdering;

        public int? ShownPosition => !isMoved ? null : part == LayerPart.End ? layer.End : layer.Start;

        public LayerDrag(MainViewModel vm, LayerOrder order, Layer layer, LayerPart part, TimelinePointer pointer)
        {
            this.vm = vm;
            this.order = order;
            this.layer = layer;
            this.part = part;
            pressed = pointer.Point;
            originalStart = layer.Start;
            originalEnd = layer.End;
        }

        public void Move(TimelinePointer pointer)
        {
            var distance = pointer.Point - pressed;
            if (part == LayerPart.Whole && !isMoved && !isOrdering && Math.Abs(distance.Y) > Math.Abs(distance.X))
            {
                if (Math.Abs(distance.Y) < LayerOrder.DragThreshold) return;
                isOrdering = true;
                order.Start(layer);
            }
            if (isOrdering)
            {
                order.Move(pointer.Point.Y);
                return;
            }

            isMoved |= Math.Abs(distance.X) >= TimelineScale.DragThreshold;
            if (!isMoved) return;

            var scale = pointer.Scale;
            var offset = scale.ToLength(distance.X);
            switch (part)
            {
                case LayerPart.Whole:
                    if (pointer.IsShift)
                    {
                        // Either of both ends
                        var targets = vm.Timeline.GetSnapFrames(layer.AnimatedProperties.SelectMany(x => x.Keyframes).ToHashSet(), true, layer).ToArray();
                        var snapped = scale.Snap(originalStart + offset, targets) - originalStart;
                        offset = snapped != offset ? snapped : scale.Snap(originalEnd + offset, targets) - originalEnd;
                    }
                    vm.Layers.MoveTime(layer, originalStart + offset - layer.Start);
                    break;

                case LayerPart.Start:
                    vm.Layers.Trim(layer, start: Snap(originalStart + offset));
                    break;

                case LayerPart.End:
                    vm.Layers.Trim(layer, end: Snap(originalEnd + offset));
                    break;
            }

            int Snap(int frame) => pointer.IsShift ? scale.Snap(frame, vm.Timeline.GetSnapFrames([], true, layer)) : frame;
        }

        public void Complete(KeyModifiers modifiers)
        {
            if (isOrdering) order.Drop();
            Cancel();
        }

        public void Cancel()
        {
            if (isOrdering) order.Cancel();
            if (isMoved) vm.Document.Commit();
        }
    }
}
