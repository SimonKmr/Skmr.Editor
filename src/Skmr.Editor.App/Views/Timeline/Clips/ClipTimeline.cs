using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Timeline.Composition;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Views.Timeline.Clips
{
    /// <summary>Shows the video with its tracks and clips, positions are frames.</summary>
    internal class ClipTimeline : ITimeline
    {
        private const int FreeSeconds = 10;

        private readonly MainViewModel vm;
        private ITimelineRow[] rows;

        private Project Project => vm.Document.Project;

        public int Length => Project.Main.Length;

        // Space for clips after the last one
        public int VisibleLength => Length + Math.Max(FreeSeconds * Project.Fps, Length / 10);
        public int PositionsPerSecond => Project.Fps;
        public int Position => vm.Compositions.IsVideo ? vm.Playback.CurrentFrame : 0;
        public IReadOnlyList<ITimelineRow> Rows => rows;
        public IReadOnlyList<(int Start, int End)> CachedRanges => vm.RenderCache.Ranges;
        public IEnumerable<int> SnapPositions => Project.Main.Layers.SelectMany(vm.Clips.GetClipSnapFrames);

        public event Action<TimelineChange>? Changed;

        public ClipTimeline(MainViewModel vm)
        {
            this.vm = vm;
            rows = CreateRows();
            vm.Document.Changed += OnChanged;
            vm.RenderCache.Changed += () => Changed?.Invoke(TimelineChange.Cache);
            vm.Clips.IsRipplingChanged += () => Changed?.Invoke(TimelineChange.Content);
            vm.Clips.ToolChanged += () => Changed?.Invoke(TimelineChange.Content);
            vm.Media.Changed += UpdateContent;
            vm.Notes.Changed += UpdateContent;

            void UpdateContent()
            {
                if (vm.Compositions.IsVideo) Changed?.Invoke(TimelineChange.Content);
            }
        }

        private ITimelineRow[] CreateRows() => [.. vm.Clips.Tracks.Select(x => new TrackRow(vm, x)), new AddTrackRow(vm.Clips)];

        private void OnChanged(Change change)
        {
            // Nothing of it can be seen
            if (!vm.Compositions.IsVideo) return;
            var result = (TimelineChange)0;
            if (change.HasFlag(Change.Frame)) result |= TimelineChange.Position;
            if ((change & (Change.Values | Change.Selection)) != 0) result |= TimelineChange.Content;
            if (change.HasFlag(Change.Structure))
            {
                result |= TimelineChange.Content;
                // Otherwise the name of a track could not be edited until the end
                if (!rows.OfType<TrackRow>().Select(x => x.Track).SequenceEqual(vm.Clips.Tracks))
                {
                    rows = CreateRows();
                    result |= TimelineChange.Rows;
                }
            }
            Changed?.Invoke(result);
        }

        /// <returns>null below the tracks</returns>
        public VideoTrack? FindTrack(double y)
        {
            foreach (var row in rows.OfType<TrackRow>())
            {
                if (y < row.Height) return row.Track;
                y -= row.Height;
            }
            return null;
        }

        /// <param name="track">null for the place below the last one</param>
        public Rect GetArea(VideoTrack? track)
        {
            double y = 0;
            foreach (var row in rows)
            {
                if ((row as TrackRow)?.Track == track) return new Rect(0, y, 0, row.Height);
                y += row.Height;
            }
            return default;
        }

        public static void DrawSnapLine(DrawingContext context, TimelineScale scale, int frame)
        {
            var x = Math.Round(scale.ToX(frame)) + 0.5;
            context.DrawLine(new Pen(Palette.Snap), new Point(x, 0), new Point(x, 10000));
        }

        public void GoTo(int position) => vm.Playback.GoTo(position);

        public string Format(int position) => TimeBox.Format(position, PositionsPerSecond);

        public string FormatPart(int position) => $"{position}f";

        public StandardCursorType? GetCursor(TimelinePointer pointer) => vm.Clips.Tool == ClipTool.Select ? StandardCursorType.Cross : null;

        public ITimelineDrag Press(TimelinePointer pointer)
        {
            if (vm.Clips.Tool == ClipTool.Select) return new SelectionDrag(vm, this, pointer);
            vm.Layers.Select(null);
            return new PositionDrag(this, pointer);
        }

        public static MenuItem CreateItem(string text, string? gesture, bool isEnabled, Action action)
        {
            var item = CompositionTimeline.CreateItem(text, isEnabled, action);
            if (gesture is not null) item.InputGesture = KeyGesture.Parse(gesture);
            return item;
        }
    }
}
