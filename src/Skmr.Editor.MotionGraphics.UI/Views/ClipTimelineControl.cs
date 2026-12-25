using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Timeline.Clips;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>The timeline of the video with its tracks and clips, and the tools for them</summary>
    internal class ClipTimelineControl : UserControl
    {
        /// <summary>Of the bar with the tools above the timeline</summary>
        public const double ToolBarHeight = 34;

        public const string RippleIcon = "M2,4 V16 M18,10 H7 M11,6 L7,10 L11,14";

        private readonly MainViewModel vm;
        private readonly ClipTimeline timeline;
        private readonly TimelineView view;

        public ClipTimelineControl(MainViewModel vm)
        {
            this.vm = vm;
            Button CreateTool(ClipTool tool, string toolTip, string icon) => Palette.CreateButton(tool.ToString(), toolTip, () => vm.Clips.Use(tool), icon);
            var select = CreateTool(ClipTool.Select, "Draw a frame around clips to select them, nothing is moved (V)", "M2,6 V2 H6 M10,2 H14 M18,2 V6 M18,10 V14 M18,18 H14 M10,18 H6 M2,18 V14 M2,10 V8 M16,2 H18 M18,16 V18 M4,18 H2");
            var edit = CreateTool(ClipTool.Edit, "Move, trim and fade clips (E)", "M5,2 V16 L8.6,12.6 L11,18 L13,17 L10.7,11.8 L15.6,11.6 Z");
            var ripple = Palette.CreateButton("Ripple", "Everything after a clip follows on all tracks when it is trimmed or deleted (R)", vm.Clips.ToggleRippling, RippleIcon);
            var snap = Palette.CreateButton("Snap", "Clips snap to other ones and to the playhead, Shift does the opposite while dragging", vm.Clips.ToggleSnapping, "M4,3 V10 A6,6 0 0 0 16,10 V3 H12 V10 A2,2 0 0 1 8,10 V3 Z M4,6 H8 M12,6 H16");
            var split = Palette.CreateButton("Split", "Split the selected clip at the playhead, or all of them if none is selected (S)", vm.Clips.Split, "M10,2 V18 M6,6 L2,10 L6,14 M14,6 L18,10 L14,14");
            var duplicate = Palette.CreateButton("Duplicate", "Duplicate the selected clips (Ctrl+D)", vm.Clips.Duplicate);
            var delete = Palette.CreateButton("Delete", "Delete the selected clips (Delete or X)", vm.Clips.Delete);
            var cache = Palette.CreateButton("Cache", "Renders the video in the background while it is paused, so that it plays smoothly. The green line shows which parts are ready.", vm.RenderCache.Toggle);
            split.Background = duplicate.Background = delete.Background = Palette.Item;
            cache.HorizontalAlignment = HorizontalAlignment.Right;

            timeline = new ClipTimeline(vm);
            view = new TimelineView(timeline, 162);
            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions($"{ToolBarHeight},1,*"),
                Children =
                {
                    new Panel
                    {
                        Margin = new(8, 0),
                        Children =
                        {
                            new StackPanel
                            {
                                Orientation = Orientation.Horizontal,
                                Spacing = 4,
                                Children = { select, edit, CreateSeparator(), ripple, snap, CreateSeparator(), split, duplicate, delete },
                            },
                            cache,
                        },
                    }.Row(0),
                    new Border { Background = Palette.Border }.Row(1),
                    view.Row(2),
                },
            };

            void Update()
            {
                Palette.SetAccent(select, vm.Clips.Tool == ClipTool.Select);
                Palette.SetAccent(edit, vm.Clips.Tool == ClipTool.Edit);
                Palette.SetAccent(ripple, vm.Clips.IsRippling);
                Palette.SetAccent(snap, vm.Clips.IsSnapping);
                Palette.SetAccent(cache, vm.RenderCache.IsEnabled);
            }
            vm.Clips.ToolChanged += Update;
            vm.Clips.IsRipplingChanged += Update;
            vm.Clips.IsSnappingChanged += Update;
            vm.RenderCache.Changed += Update;
            Update();
        }

        private static Border CreateSeparator() => new() { Width = 1, Height = 18, Margin = new(6, 0), Background = Palette.Groove };

        /// <summary>For a clip that is dragged from another control</summary>
        public ITimelineDrag CreateDrag(Layer clip) => new NewClipDrag(vm, timeline, clip);

        public void Drag(ITimelineDrag drag, PointerEventArgs e) => view.DragFromOutside(drag, e);

        public void Drop(ITimelineDrag drag, PointerEventArgs e) => view.DropFromOutside(drag, e);

        /// <summary>The clip was not dropped.</summary>
        public void CancelDrag() => view.CancelDragFromOutside();
    }
}
