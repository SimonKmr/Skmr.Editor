using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Timeline.Notes;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.App.Views.Timeline.Sounds
{
    /// <summary>Shows the notes and the waveform of the opened sound.</summary>
    internal class SoundTimeline : ITimeline
    {
        private readonly SoundsViewModel vm;

        public int Length => vm.Selected?.Length ?? 1;
        public int PositionsPerSecond => SoundViewModel.PositionsPerSecond;
        public int Position => vm.Selected?.Position ?? 0;
        public IReadOnlyList<ITimelineRow> Rows { get; }

        public event Action<TimelineChange>? Changed;

        public SoundTimeline(SoundsViewModel vm, NotesViewModel notes)
        {
            this.vm = vm;
            Rows = [.. new NoteRows(notes, this, x => Changed?.Invoke(x)).Rows, new WaveformRow(() => vm.Selected?.Waveform, SoundViewModel.PositionsPerSecond, 200)];
            vm.SelectionChanged += () => Changed?.Invoke(TimelineChange.Subject | TimelineChange.Position | TimelineChange.Content);
            vm.PositionChanged += () => Changed?.Invoke(TimelineChange.Position);
            vm.Changed += () => Changed?.Invoke(TimelineChange.Content);
        }

        public void GoTo(int position) => vm.GoTo(position);

        public string Format(int position) => TimeSpan.FromSeconds(position / (double)PositionsPerSecond).ToString(@"hh\:mm\:ss\.ff");

        public string FormatPart(int position) => $".{position:00}";

        public ITimelineDrag Press(TimelinePointer pointer) => new PositionDrag(this, pointer);
    }
}
