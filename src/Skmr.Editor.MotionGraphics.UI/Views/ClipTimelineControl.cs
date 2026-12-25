using Avalonia.Controls;
using Avalonia.Input;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Timeline.Clips;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>The timeline of the video with its tracks and clips</summary>
    internal class ClipTimelineControl : UserControl
    {
        private readonly MainViewModel vm;
        private readonly ClipTimeline timeline;
        private readonly TimelineView view;

        public ClipTimelineControl(MainViewModel vm)
        {
            this.vm = vm;
            var snap = Palette.CreateButton("Snap", "Clips snap to other ones and to the playhead, Shift does the opposite while dragging", vm.Clips.ToggleSnapping);
            var cache = Palette.CreateButton("Cache", "Renders the video in the background while it is paused, so that it plays smoothly. The green line shows which parts are ready.", vm.RenderCache.Toggle);
            timeline = new ClipTimeline(vm);
            Content = view = new TimelineView(timeline, 162,
                Palette.CreateButton("Split", "Split the selected clip at the playhead, or all of them if none is selected (S)", vm.Clips.Split),
                Palette.CreateButton("Duplicate", "Duplicate the clip (Ctrl+D)", vm.Clips.Duplicate),
                Palette.CreateButton("Delete", "Delete the clip", vm.Clips.Delete),
                snap,
                cache);

            void Update()
            {
                Show(snap, vm.Clips.IsSnapping);
                Show(cache, vm.RenderCache.IsEnabled);
            }
            static void Show(Button button, bool isOn)
            {
                button.Background = isOn ? Palette.Accent : Palette.Item;
                button.Foreground = isOn ? Palette.Track : Palette.Text;
            }
            vm.Clips.IsSnappingChanged += Update;
            vm.RenderCache.Changed += Update;
            Update();
        }

        /// <summary>For a clip that is dragged from another control</summary>
        public ITimelineDrag CreateDrag(Layer clip) => new NewClipDrag(vm, timeline, clip);

        public void Drag(ITimelineDrag drag, PointerEventArgs e) => view.DragFromOutside(drag, e);

        public void Drop(ITimelineDrag drag, PointerEventArgs e) => view.DropFromOutside(drag, e);

        /// <summary>The clip was not dropped.</summary>
        public void CancelDrag() => view.CancelDragFromOutside();
    }
}
