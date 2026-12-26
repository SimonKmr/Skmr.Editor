using Avalonia.Input;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.Material.Views.Timeline.Notes
{
    /// <summary>The rows for segments and markers of a timeline that shows the opened file</summary>
    public class NoteRows
    {
        private readonly SegmentRow segments;
        private int lanes;

        public IReadOnlyList<ITimelineRow> Rows { get; }

        /// <param name="changed">For the event of the timeline</param>
        public NoteRows(NotesViewModel vm, ITimeline timeline, Action<TimelineChange> changed)
        {
            segments = new(vm, timeline);
            Rows = [segments, new MarkerRow(vm, timeline)];
            lanes = segments.Lanes;
            void Update()
            {
                var isResized = segments.Lanes != lanes;
                lanes = segments.Lanes;
                changed(isResized ? TimelineChange.Rows | TimelineChange.Content : TimelineChange.Content);
            }
            vm.OpenedChanged += Update;
            vm.SelectionChanged += Update;
        }

        /// <summary>Holding them must not add several ones.</summary>
        public static IReadOnlyList<Key> SingleKeys { get; } = [Key.Q, Key.W];

        /// <returns>What a key does at the time of the playhead, null for nothing</returns>
        public static Action? GetCommand(NotesViewModel vm, Key key, TimeSpan time) => key switch
        {
            Key.Q => () => vm.AddMarker(time),
            Key.W => () => vm.ToggleSegment(time),
            Key.Enter when vm.Selected is not null => vm.EditName,
            _ => GetDeleteCommand(vm, key),
        };

        /// <returns>null if the key does not delete, or nothing is selected</returns>
        public static Action? GetDeleteCommand(NotesViewModel vm, Key key)
            => key is Key.Delete or Key.X && vm.Selected is { } note ? () => vm.Delete(note) : null;
    }
}
