using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Timeline.Sounds;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Videos
{
    /// <summary>Shows the sound of the selected video and everything that the analyzer knows about it.</summary>
    internal class VideoTimeline : ITimeline
    {
        private readonly VideosViewModel vm;
        private IReadOnlyList<AnalysisTrack> tracks = [];
        private ITimelineRow[] rows = [];
        private VideoViewModel? shown;
        private bool showsSound;

        public int Length => vm.Selected?.Length ?? 1;
        public int PositionsPerSecond => VideoViewModel.PositionsPerSecond;
        public int Position => vm.Selected?.Position ?? 0;
        public IReadOnlyList<ITimelineRow> Rows => rows;

        public event Action<TimelineChange>? Changed;

        public VideoTimeline(VideosViewModel vm)
        {
            this.vm = vm;
            vm.SelectionChanged += () => Update(TimelineChange.Subject | OtherContent);
            vm.PositionChanged += () => Changed?.Invoke(TimelineChange.Position);
            vm.VideoChanged += video =>
            {
                if (video == vm.Selected) Update(OtherContent);
            };
            // Otherwise it would scroll back to the playhead all the time
            vm.SoundChanged += () => Update(TimelineChange.Content);
            Update(OtherContent);
        }

        private const TimelineChange OtherContent = TimelineChange.Position | TimelineChange.Content;

        private void Update(TimelineChange change)
        {
            var video = vm.Selected;
            var current = video?.Tracks ?? [];
            var hasSound = video is { Waveform: not null } or { SoundError: not null };
            if (video != shown || current != tracks || hasSound != showsSound)
            {
                (shown, tracks, showsSound) = (video, current, hasSound);
                var graphs = tracks.Select(x => new GraphRow(video!, x));
                rows = hasSound ? [new WaveformRow(() => video!.Waveform, PositionsPerSecond, 72, () => video!.SoundError), .. graphs] : [.. graphs];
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
