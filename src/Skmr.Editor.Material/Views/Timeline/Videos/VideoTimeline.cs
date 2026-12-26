using Skmr.Editor.Material.Sound;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Timeline.Notes;
using Skmr.Editor.Material.Views.Timeline.Sounds;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.Views.Timeline.Videos
{
    /// <summary>Shows the notes and the sounds of the selected video, and everything that the analyzer knows about it.</summary>
    public class VideoTimeline : ITimeline
    {
        private readonly VideosViewModel vm;
        private readonly NoteRows notes;
        private IReadOnlyList<AnalysisTrack> tracks = [];
        private ITimelineRow[] rows = [];
        private VideoViewModel? shown;
        private IReadOnlyList<SoundTrackViewModel> sounds = [];
        private IReadOnlyDictionary<int, string>? names;

        public int Length => vm.Selected?.Length ?? 1;
        public int PositionsPerSecond => VideoViewModel.PositionsPerSecond;
        public int Position => vm.Selected?.Position ?? 0;
        public IReadOnlyList<ITimelineRow> Rows => rows;

        public event Action<TimelineChange>? Changed;

        public VideoTimeline(VideosViewModel vm, NotesViewModel notes)
        {
            this.vm = vm;
            this.notes = new(notes, this, x => Changed?.Invoke(x));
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
            var currentSounds = video?.Sounds ?? [];
            Action? continueRenaming = null;
            if (video != shown || current != tracks || currentSounds != sounds || video?.SoundNames != names)
            {
                (shown, tracks, sounds, names) = (video, current, currentSounds, video?.SoundNames);
                var graphs = tracks.Select(x => new GraphRow(video!, x, title: video!.GetSoundName(x.Info) is { } name ? $"{x.Info.Measurement}, {name}" : null));
                IEnumerable<ITimelineRow> waveforms = sounds is [var single] ? [new WaveformRow(() => single.Waveform, PositionsPerSecond, 72, () => single.Error)]
                    : sounds.Select(x => new SoundTrackRow(vm, video!, x));
                var old = rows.OfType<SoundTrackRow>().ToArray();
                rows = [.. notes.Rows, .. waveforms, .. graphs];
                // For example because the analysis of the video was completed in the meantime
                foreach (var row in rows.OfType<SoundTrackRow>())
                {
                    if (old.FirstOrDefault(row.IsSame)?.InterruptRenaming() is { } next) continueRenaming = () => next(row);
                }
                change |= TimelineChange.Rows;
            }
            Changed?.Invoke(change);
            continueRenaming?.Invoke();
        }

        public void GoTo(int position) => vm.GoTo(position);

        public string Format(int position) => TimeSpan.FromSeconds(position / (double)PositionsPerSecond).ToString(@"hh\:mm\:ss\.f");

        public string FormatPart(int position) => $".{position}";

        public ITimelineDrag Press(TimelinePointer pointer) => new PositionDrag(this, pointer);
    }
}
