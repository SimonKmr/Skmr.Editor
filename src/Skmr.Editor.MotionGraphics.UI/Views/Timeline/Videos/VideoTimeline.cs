using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Videos
{
    /// <summary>Shows everything that the analyzer knows about the selected video.</summary>
    internal class VideoTimeline : ITimeline
    {
        private readonly VideosViewModel vm;
        private IReadOnlyList<AnalysisTrack> tracks = [];
        private ITimelineRow[] rows = [];

        public int Length => vm.Selected?.Length ?? 1;
        public int PositionsPerSecond => VideoViewModel.PositionsPerSecond;
        public int Position => vm.Selected?.Position ?? 0;
        public IReadOnlyList<ITimelineRow> Rows => rows;

        public event Action<TimelineChange>? Changed;

        public VideoTimeline(VideosViewModel vm)
        {
            this.vm = vm;
            vm.SelectionChanged += () => Update(TimelineChange.Subject);
            vm.PositionChanged += () => Changed?.Invoke(TimelineChange.Position);
            vm.VideoChanged += video =>
            {
                if (video == vm.Selected) Update();
            };
            Update();
        }

        private void Update(TimelineChange change = 0)
        {
            var current = vm.Selected?.Tracks ?? [];
            change |= TimelineChange.Position | TimelineChange.Content;
            if (current != tracks)
            {
                tracks = current;
                rows = tracks.Select(x => new GraphRow(vm.Selected!, x)).ToArray();
                change |= TimelineChange.Rows;
            }
            Changed?.Invoke(change);
        }

        public void GoTo(int position) => vm.GoTo(position);

        public string Format(int position) => TimeSpan.FromSeconds(position / (double)PositionsPerSecond).ToString(@"hh\:mm\:ss\.f");

        public string FormatPart(int position) => $".{position}";

        public ITimelineDrag Press(TimelinePointer pointer) => new PositionDrag(this, pointer);
    }
}
