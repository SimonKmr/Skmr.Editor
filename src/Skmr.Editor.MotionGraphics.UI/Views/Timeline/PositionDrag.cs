using Avalonia.Input;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline
{
    /// <summary>Moves the playhead.</summary>
    internal class PositionDrag : ITimelineDrag
    {
        private readonly ITimeline timeline;

        public PositionDrag(ITimeline timeline, TimelinePointer pointer)
        {
            this.timeline = timeline;
            Move(pointer);
        }

        public void Move(TimelinePointer pointer)
            => timeline.GoTo(pointer.IsShift ? pointer.Scale.Snap(pointer.Position, timeline.SnapPositions) : pointer.Position);

        public void Complete(KeyModifiers modifiers) { }
        public void Cancel() { }
    }
}
