using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Timeline.Clips;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Director
{
    /// <summary>The video as it would be created. Its clips can only be selected.</summary>
    internal class ExampleTimeline : ITimeline
    {
        private readonly DirectorViewModel vm;
        private Project? shown;

        private Project Project => vm.Example.Project;

        public int Length => Project.Length;
        public int PositionsPerSecond => Project.Fps;
        public int Position => vm.Playback.CurrentFrame;
        public IReadOnlyList<ITimelineRow> Rows { get; private set; } = [];
        public IEnumerable<int> SnapPositions => Project.Main.Layers.SelectMany(x => new[] { x.Start, x.End });

        public event Action<TimelineChange>? Changed;

        public ExampleTimeline(MainViewModel main)
        {
            vm = main.Director;
            vm.ExampleChanged += Update;
            vm.Example.Changed += change =>
            {
                if (change == Change.Frame) Changed?.Invoke(TimelineChange.Position);
            };
            main.Media.Changed += () =>
            {
                if (vm.IsActive) Changed?.Invoke(TimelineChange.Content);
            };
        }

        private void Update()
        {
            var change = TimelineChange.Content;
            if (shown != Project)
            {
                shown = Project;
                Rows = [.. Project.Main.Tracks.Select(x => new ExampleRow(vm, x))];
                change |= TimelineChange.Rows;
            }
            Changed?.Invoke(change);
        }

        public void GoTo(int position) => vm.Playback.GoTo(position);
        public string Format(int position) => TimeBox.Format(position, PositionsPerSecond);
        public string FormatPart(int position) => $"{position}f";
        public ITimelineDrag Press(TimelinePointer pointer) => new PositionDrag(this, pointer);
    }

    internal class ExampleRow : ITimelineRow
    {
        private readonly DirectorViewModel vm;
        private readonly VideoTrack track;

        public double Height => TrackRow.GetHeight(track);
        public Control Header { get; }

        public ExampleRow(DirectorViewModel vm, VideoTrack track)
        {
            (this.vm, this.track) = (vm, track);
            Header = new TextBlock
            {
                Text = track.Name,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = Palette.Text,
                Margin = new(8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
        }

        public void Refresh() { }

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            foreach (var clip in vm.Clips.GetClips(track))
            {
                var bar = TrackRow.GetBar(clip, area, scale);
                if (bar.Right <= 0 || bar.Left >= area.Width) continue;
                // What only fills a gap can be another part of the videos after the next change
                using var opacity = context.PushOpacity(vm.GetPlace(clip) is { IsChosen: false, Column: not null } && clip != vm.SelectedClip ? 0.6 : 1);
                TrackRow.DrawClip(context, vm.Clips, clip, bar, area.Width, scale, clip == vm.SelectedClip);
            }
        }

        // The playhead moves as well, therefore the timeline gets the rest
        public ITimelineDrag? Press(TimelinePointer pointer)
        {
            var frame = pointer.Scale.ToFrame(pointer.Point.X);
            if (vm.Clips.GetClips(track).FirstOrDefault(x => frame >= x.Start && frame < x.End) is Layer clip) vm.SelectClip(clip);
            return null;
        }
    }
}
