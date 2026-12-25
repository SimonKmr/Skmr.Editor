using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Files;
using Skmr.Editor.MotionGraphics.UI.Views.Timeline.Videos;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Skmr.Editor.MotionGraphics.UI.Views.Director
{
    /// <summary>What is known about the whole video that the selected clip shows a part of. Another part can be chosen in it.</summary>
    internal class AnalysisTimeline : ITimeline
    {
        private readonly DirectorViewModel vm;
        private VideoViewModel? shown;
        private IReadOnlyList<AnalysisTrack> tracks = [];
        private string? waiting;

        private Layer? Clip => vm.SelectedVideo is null ? null : vm.SelectedClip;
        private double Fps => vm.Example.Project.Fps;

        public int Length => vm.SelectedVideo?.Length ?? 1;
        public int PositionsPerSecond => VideoViewModel.PositionsPerSecond;

        /// <summary>The part of the video that the clip shows</summary>
        public (double Start, double End)? Range => Clip is { Element: Video video } clip
            ? (video.VideoStart * PositionsPerSecond, (video.VideoStart + (clip.End - clip.Start) / Fps) * PositionsPerSecond) : null;

        /// <summary>The picture of the example at its playhead, as far as the clip is visible there</summary>
        public int Position => Clip is { Element: Video video } clip
            ? Math.Clamp((int)((video.VideoStart + (Math.Clamp(vm.Playback.CurrentFrame, clip.Start, clip.End - 1) - clip.Start) / Fps) * PositionsPerSecond), 0, Length - 1) : 0;

        public IReadOnlyList<ITimelineRow> Rows { get; private set; } = [];
        public event Action<TimelineChange>? Changed;

        public AnalysisTimeline(MainViewModel main)
        {
            vm = main.Director;
            vm.ExampleChanged += () => Update(TimelineChange.Content);
            vm.Example.Changed += change =>
            {
                if (change == Change.Frame && shown is not null) UpdatePosition(TimelineChange.Position);
            };
            main.Videos.VideoChanged += video =>
            {
                if (video == shown) Update(TimelineChange.Content);
            };
        }

        private void Update(TimelineChange change)
        {
            var video = vm.SelectedVideo;
            var state = video is null ? null : $"{video.State} {video.AnalysisError}";
            if (video != shown || tracks != (video?.Tracks ?? []) || state != waiting)
            {
                if (video != shown) change |= TimelineChange.Subject;
                (shown, tracks, waiting) = (video, video?.Tracks ?? [], state);
                var rows = new List<ITimelineRow>();
                if (video is not null)
                {
                    foreach (var track in tracks) rows.Add(new GraphRow(video, track));
                    rows.Add(new ShotRow(vm, video));
                }
                Rows = rows;
                change |= TimelineChange.Rows;
            }
            UpdatePosition(change);
        }

        // The curves show their value there
        private void UpdatePosition(TimelineChange change)
        {
            if (shown is not null) shown.Position = Position;
            Changed?.Invoke(change);
        }

        public void GoTo(int position) { }
        public string Format(int position) => Clip is null ? "" : TimeSpan.FromSeconds(position / (double)PositionsPerSecond).ToString(@"hh\:mm\:ss\.f");
        public string FormatPart(int position) => $".{position}";

        public StandardCursorType? GetCursor(TimelinePointer pointer) => IsInRange(pointer) ? StandardCursorType.SizeWestEast : null;

        private bool IsInRange(TimelinePointer pointer) => Range is var (start, end) && pointer.Scale.ToFrame(pointer.Point.X) is var position && position >= start && position <= end;

        public ITimelineDrag? Press(TimelinePointer pointer)
        {
            if (Range is not var (start, end) || Clip is not { Element: Video video } clip || vm.GetPlace(clip) is not { Column: { } column } place) return null;
            var position = pointer.Scale.ToFrame(pointer.Point.X);
            // Somewhere else the part jumps there first
            var offset = IsInRange(pointer) ? position - start : (end - start) / 2;
            var drag = new RangeDrag(vm, place.Passage, column, video.VideoPath, video.VideoStart, offset, end - start, Length);
            if (!IsInRange(pointer)) drag.Move(pointer);
            return drag;
        }

        /// <summary>Chooses the part of the video. If it only filled a gap, it is chosen for the passage from now on.</summary>
        private class RangeDrag(DirectorViewModel vm, int passage, PlanColumn column, string path, double origin, double offset, double length, int maximum) : ITimelineDrag
        {
            private PlanContent? before;
            private bool isMoved;

            public void Move(TimelinePointer pointer)
            {
                var start = Math.Clamp(pointer.Scale.ToFrame(pointer.Point.X) - offset, 0, Math.Max(0, maximum - length)) / VideoViewModel.PositionsPerSecond;
                if (!isMoved && Math.Abs(start - origin) * VideoViewModel.PositionsPerSecond * pointer.Scale.PixelsPerFrame < TimelineScale.DragThreshold) return;
                if (vm.Passages.Count <= passage) return;
                if (!isMoved) before = vm.Passages[passage].Entry?.Contents.GetValueOrDefault(column.Id);
                isMoved = true;
                vm.SetContent(vm.Passages[passage], column, new(PlanContentKind.File, path, Start: Math.Round(start, 2)), isCompleted: false);
            }

            public void Complete(KeyModifiers modifiers)
            {
                if (isMoved) vm.CompleteEdit();
            }

            public void Cancel()
            {
                if (isMoved && vm.Passages.Count > passage) vm.SetContent(vm.Passages[passage], column, before);
            }
        }
    }

    /// <summary>The parts of the video that can fill gaps</summary>
    internal class ShotRow : ITimelineRow
    {
        private readonly DirectorViewModel vm;
        private readonly VideoViewModel video;

        public double Height => 30;
        public Control Header { get; }

        public ShotRow(DirectorViewModel vm, VideoViewModel video)
        {
            (this.vm, this.video) = (vm, video);
            Header = new TextBlock { Text = "Shots", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, Margin = new(8, 0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(Header, "Between cuts and hectic movements, gaps are only filled with these parts");
        }

        public void Refresh() { }

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            var shots = vm.GetShots(video.Path);
            for (int i = 0; i < shots.Count; i++)
            {
                var left = scale.ToX(shots[i].Start * VideoViewModel.PositionsPerSecond);
                var bar = new Rect(left, area.Top + 3, Math.Max(2, scale.ToX(shots[i].End * VideoViewModel.PositionsPerSecond) - left - 1), area.Height - 7);
                if (bar.Right < 0 || bar.Left > area.Width) continue;
                context.DrawRectangle(Palette.Graphic, null, bar, 3, 3);
                if (bar.Width < 24) continue;
                var name = video.Analysis is null ? video.State == AnalysisState.None ? "Not analyzed yet, the whole video can be used" : VideoTexts.GetState(video) : (i + 1).ToString(CultureInfo.InvariantCulture);
                var text = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, Palette.Text);
                using var clip = context.PushClip(bar);
                context.DrawText(text, new Point(Math.Max(0, bar.Left) + 5, bar.Center.Y - text.Height / 2));
            }
        }
    }
}
