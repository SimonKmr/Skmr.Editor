using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.App.Directing;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Timeline.Videos;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.UI.Components.Timeline;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>A value over the time of the video that can be shown</summary>
    /// <param name="IsRule">Defined in the rules, otherwise it is measured</param>
    internal record AnalysisCurve(string Name, bool IsRule, AnalysisTrack Track)
    {
        /// <summary>The user wrote it down</summary>
        public bool IsNote => !IsRule && Track.Info.IsNote;
    }

    /// <summary>What is known about the whole video that the selected clip shows a part of. Another part can be chosen in it.</summary>
    internal class AnalysisTimeline : ITimeline
    {
        // There is less space than in the area Files
        private const double CurveHeight = 48;

        private readonly DirectorViewModel vm;
        private VideoViewModel? shown;
        private VideoAnalysis? analysis;
        private VideoRules? rules;

        // Only the ones that were switched, by their names
        private readonly Dictionary<string, bool> switched = [];
        private string? waiting;

        // Names of the curves that were moved, all others follow in their own order
        private readonly List<string> order = [];
        private readonly RowOrder rowOrder;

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
        public Control Overlay => rowOrder;
        public event Action<TimelineChange>? Changed;

        /// <summary>First the measured ones, then what the user wrote down, then those of the rules</summary>
        public IReadOnlyList<AnalysisCurve> Curves { get; private set; } = [];

        /// <summary>Other curves exist, or others are visible</summary>
        public event Action? CurvesChanged;

        /// <summary>The first one of both kinds, until something else was chosen</summary>
        public bool IsCurveVisible(AnalysisCurve curve) => switched.TryGetValue(curve.Name, out var isVisible) ? isVisible : Curves.First(x => x.IsRule == curve.IsRule) == curve;

        public void ToggleCurve(AnalysisCurve curve)
        {
            switched[curve.Name] = !IsCurveVisible(curve);
            CreateRows();
            Changed?.Invoke(TimelineChange.Rows | TimelineChange.Content);
        }

        private IEnumerable<AnalysisCurve> VisibleCurves => Curves.Where(IsCurveVisible).OrderBy(x => order.IndexOf(x.Name) is >= 0 and var index ? index : int.MaxValue);

        private void MoveCurve(int index, int target)
        {
            var names = VisibleCurves.Select(x => x.Name).ToList();
            var name = names[index];
            names.RemoveAt(index);
            names.Insert(target > index ? target - 1 : target, name);
            // Hidden ones keep their order behind them
            order.RemoveAll(names.Contains);
            order.InsertRange(0, names);
            CreateRows();
            Changed?.Invoke(TimelineChange.Rows | TimelineChange.Content);
        }

        public AnalysisTimeline(MainViewModel main)
        {
            vm = main.Director;
            rowOrder = new RowOrder(() => Rows, x => x is GraphRow, _ => false, MoveCurve);
            vm.ExampleChanged += () => Update(TimelineChange.Content);
            vm.Rules.ResultsChanged += () =>
            {
                if (vm.IsActive) Update(TimelineChange.Content);
            };
            vm.Example.Changed += change =>
            {
                if (change == Change.Frame && shown is not null) Changed?.Invoke(TimelineChange.Position);
            };
            main.Videos.VideoChanged += video =>
            {
                if (vm.IsActive && video == shown) Update(TimelineChange.Content);
            };
        }

        private void Update(TimelineChange change)
        {
            var video = vm.SelectedVideo;
            var state = video is null ? null : $"{video.State} {video.AnalysisError} {string.Join('/', video.Tracks.Select(x => video.GetSoundName(x.Info)))}";
            var found = video is null ? null : vm.Rules.Get(video);
            var known = video is null ? null : vm.Rules.GetAnalysis(video);
            if (video != shown || found != rules || !ReferenceEquals(known, analysis) || state != waiting)
            {
                if (video != shown) change |= TimelineChange.Subject;
                (shown, analysis, rules, waiting) = (video, known, found, state);
                var notes = known?.Notes.GetData().Select(x => new AnalysisTrack(x, known.GetValues(x))) ?? [];
                Curves = [.. (video?.Tracks ?? []).Concat(notes).Select(x => new AnalysisCurve(GraphRow.GetName(x, false), false, x)), .. (rules?.Tracks ?? []).Select(x => new AnalysisCurve(GraphRow.GetName(x, true), true, x))];
                CreateRows();
                change |= TimelineChange.Rows;
            }
            Changed?.Invoke(change);
        }

        private void CreateRows()
        {
            var rows = new List<ITimelineRow>();
            if (shown is not null)
            {
                // The result comes first, so that it is visible without scrolling
                if (rules is not { HasScenes: true }) rows.Add(new SceneRow(shown, "Shots", [], isKnown: false));
                // In the order of the rules, also those that found nothing
                else foreach (var name in vm.Rules.Valid!.Definitions.Where(x => x.Kind == DefinitionKind.Scene).Select(x => x.Name)) rows.Add(new SceneRow(shown, name, [.. rules.Scenes.Where(x => x.Name == name)]));
                foreach (var (curve, index) in VisibleCurves.Select((x, i) => (x, i)).ToArray())
                {
                    var limits = vm.Rules.Valid?.Limits.Where(x => x.Track == curve.Name).DistinctBy(x => x.Variable).Select(x => (x.Variable, x.Value)).ToArray();
                    var row = new GraphRow(shown, curve.Track, () => TimeSpan.FromSeconds(Position / (double)PositionsPerSecond), curve.IsRule, limits, detail: curve.IsRule ? null : shown.GetSoundName(curve.Track.Info)) { Height = CurveHeight };
                    rowOrder.Attach(row.Header, () => index);
                    rows.Add(row);
                }
            }
            Rows = rows;
            CurvesChanged?.Invoke();
        }

        public void GoTo(int position) { }
        public string Format(int position) => Clip is null ? "" : TimeSpan.FromSeconds(position / (double)PositionsPerSecond).ToString(@"hh\:mm\:ss\.f");
        public string FormatPart(int position) => $".{position}";

        public StandardCursorType? GetCursor(TimelinePointer pointer) => vm.CanChoosePart && IsInRange(pointer) ? StandardCursorType.SizeWestEast : null;

        private bool IsInRange(TimelinePointer pointer) => Range is var (start, end) && pointer.Scale.ToFrame(pointer.Point.X) is var position && position >= start && position <= end;

        private (CurveExplanation Explanation, Control Content)? explained;

        public TimelineHover? Hover(TimelinePointer pointer)
        {
            var seconds = pointer.Scale.ToFrame(pointer.Point.X) / PositionsPerSecond;
            if (shown is null || seconds < 0 || seconds >= shown.Length / (double)PositionsPerSecond) return null;

            var y = pointer.Point.Y;
            foreach (var row in Rows)
            {
                if (y >= row.Height)
                {
                    y -= row.Height;
                    continue;
                }
                var name = row is GraphRow graph ? graph.Name : (row as SceneRow)?.Scene;
                if (name is null || CurveExplanation.Create(shown, analysis, rules, name, seconds) is not { } explanation) return null;
                // The window stays the same while the mouse is above the same picture
                if (explained?.Explanation != explanation) explained = (explanation, new ExplanationView(explanation));
                return new TimelineHover(explained.Value.Content, context => DrawPoints(context, pointer));
            }
            return null;
        }

        private void DrawPoints(DrawingContext context, TimelinePointer pointer)
        {
            double top = 0;
            foreach (var row in Rows)
            {
                if (row is GraphRow graph) graph.DrawPoint(context, new Rect(0, top, 0, row.Height), pointer.Scale, pointer.Point.X);
                top += row.Height;
            }
        }

        public ITimelineDrag? Press(TimelinePointer pointer)
        {
            if (!vm.CanChoosePart || Range is not var (start, end) || Clip is not { Element: Video video } clip || vm.GetPlace(clip) is not { Column: { } column } place) return null;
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
            // A segment keeps its length
            private readonly double? segment = vm.GetContents(vm.Passages[passage], column, out _) is [{ Kind: PlanContentKind.File } content] ? content.End - content.Start : null;
            private PlanContent? before;
            private bool isMoved;

            public void Move(TimelinePointer pointer)
            {
                var start = Math.Clamp(pointer.Scale.ToFrame(pointer.Point.X) - offset, 0, Math.Max(0, maximum - Math.Max(length, (segment ?? 0) * VideoViewModel.PositionsPerSecond))) / VideoViewModel.PositionsPerSecond;
                if (!isMoved && Math.Abs(start - origin) * VideoViewModel.PositionsPerSecond * pointer.Scale.PixelsPerFrame < TimelineScale.DragThreshold) return;
                if (vm.Passages.Count <= passage) return;
                if (!isMoved) before = vm.Passages[passage].Entry?.Contents.GetValueOrDefault(column.Id);
                isMoved = true;
                vm.SetContent(vm.Passages[passage], column, new(PlanContentKind.File, path, Start: Math.Round(start, 2), End: Math.Round(start, 2) + segment), isCompleted: false);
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
}
