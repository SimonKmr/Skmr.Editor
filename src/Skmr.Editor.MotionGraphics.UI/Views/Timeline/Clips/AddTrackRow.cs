using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Clips
{
    /// <summary>The last row, it adds a new track.</summary>
    internal class AddTrackRow : ITimelineRow
    {
        public double Height => 30;
        public Control Header { get; }

        public AddTrackRow(ClipsViewModel vm)
        {
            MenuItem CreateItem(string text, TrackKind kind) => ClipTimeline.CreateItem(text, null, true, () => vm.AddTrack(kind));
            var button = Palette.CreateButton("+ Track", "Adds a new track", () => { });
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.Margin = new(6, 0);
            button.Flyout = new MenuFlyout
            {
                Items = { CreateItem("Motion graphics", TrackKind.Graphic), CreateItem("Video", TrackKind.Video), CreateItem("Audio", TrackKind.Audio) },
            };
            Header = button;
        }

        public void Refresh() { }

        public void Draw(DrawingContext context, Rect area, TimelineScale scale) { }
    }
}
