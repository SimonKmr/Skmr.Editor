using Avalonia.Controls;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Timeline.Composition;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>The timeline of the composition with its layers and keyframes</summary>
    internal class TimelineControl : UserControl
    {
        public TimelineControl(MainViewModel vm) => Content = new TimelineView(new CompositionTimeline(vm), 390,
            Palette.CreateButton("▲", "Bring the layer forward", () => vm.Layers.Move(-1)),
            Palette.CreateButton("▼", "Send the layer backward", () => vm.Layers.Move(1)),
            Palette.CreateButton("Duplicate", "Duplicate the layer (Ctrl+D)", vm.Layers.Duplicate),
            Palette.CreateButton("Delete", "Delete the layer", vm.Layers.Delete));
    }
}
