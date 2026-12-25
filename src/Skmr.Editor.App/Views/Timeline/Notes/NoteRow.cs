using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Timeline.Composition;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.App.Views.Timeline.Notes
{
    /// <summary>The markers or the segments of the opened file. They can be moved, and segments can also be trimmed or drawn with the mouse.</summary>
    internal abstract class NoteRow : ITimelineRow
    {
        protected const double Padding = 3;

        // Below the row, so that it is visible to what a note belongs
        private const double AllRows = 10000;

        protected readonly NotesViewModel vm;
        protected readonly ITimeline timeline;
        private readonly Button add;

        public abstract double Height { get; }
        public Control Header { get; }

        protected IEnumerable<TimeNote> Notes => vm.Opened.Times.Where(x => x.IsSegment == IsSegment);
        protected abstract bool IsSegment { get; }

        protected NoteRow(NotesViewModel vm, ITimeline timeline, string name, string toolTip)
        {
            (this.vm, this.timeline) = (vm, timeline);
            add = Palette.CreateButton("", toolTip, Add);
            add.Background = Palette.Item;
            add.FontSize = 11;
            Header = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Margin = new(8, 0),
                Children =
                {
                    new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center }.Col(0),
                    add.Col(1),
                },
            };
        }

        protected abstract void Add();
        protected abstract string AddText { get; }

        public void Refresh()
        {
            add.Content = AddText;
            add.IsEnabled = vm.CanEdit;
        }

        protected TimeSpan ToTime(int position) => TimeSpan.FromSeconds(position / (double)timeline.PositionsPerSecond);
        protected double ToX(TimelineScale scale, TimeSpan time) => scale.ToX(time.TotalSeconds * timeline.PositionsPerSecond);

        public abstract void Draw(DrawingContext context, Rect area, TimelineScale scale);

        protected static FormattedText CreateText(string text, IBrush color, double width) => new(text.ReplaceLineEndings(" "), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, color)
        {
            MaxTextWidth = Math.Max(1, width),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

        protected static Rect GetAllRows(Rect area, double left, double right) => new(left, area.Top, right - left, AllRows);

        #region Mouse

        /// <returns>The note below the mouse and whether it is one of its ends, null if there is none</returns>
        protected abstract (TimeNote Note, NotePart Part)? Find(TimelinePointer pointer);

        public StandardCursorType? GetCursor(TimelinePointer pointer)
            => vm.CanEdit && Find(pointer)?.Part is NotePart.Start or NotePart.End ? StandardCursorType.SizeWestEast : null;

        public virtual ITimelineDrag? Press(TimelinePointer pointer)
        {
            if (Find(pointer) is not var (note, part))
            {
                vm.Select(null);
                return null;
            }
            vm.Select(note);
            if (pointer.ClickCount == 2) vm.EditName();
            return new NoteDrag(vm, timeline, note, part, pointer);
        }

        public TimelineHover? Hover(TimelinePointer pointer)
        {
            if (Find(pointer) is not var (note, _)) return null;
            var content = new StackPanel
            {
                Spacing = 3,
                MaxWidth = 300,
                Children =
                {
                    Palette.CreateTitle(note.Name).Margin(0),
                    new TextBlock { Text = NoteTexts.GetTime(note), FontSize = 11, Foreground = Palette.DimText },
                },
            };
            if (note.Text != "") content.Children.Add(new TextBlock { Text = note.Text, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            return new TimelineHover(content);
        }

        public ContextMenu? CreateMenu(TimelinePointer pointer)
        {
            if (Find(pointer) is not var (note, _)) return null;
            vm.Select(note);
            var delete = CompositionTimeline.CreateItem("Delete", vm.CanEdit, () => vm.Delete(note));
            delete.InputGesture = new KeyGesture(Key.Delete);
            return new ContextMenu
            {
                Items =
                {
                    CompositionTimeline.CreateItem("Edit", vm.CanEdit, vm.EditName),
                    CompositionTimeline.CreateItem("Go to", true, () => vm.GoTo(note)),
                    delete,
                },
            };
        }

        #endregion
    }

    internal enum NotePart { Whole, Start, End }

    /// <summary>Segments that overlap are below each other</summary>
    internal class SegmentRow(NotesViewModel vm, ITimeline timeline)
        : NoteRow(vm, timeline, "Segments", "Marks a part of the file: I is the beginning, O the end. You can also draw it with the mouse")
    {
        private const double LaneHeight = 26;
        private const double EdgeWidth = 6;

        public override double Height => Math.Max(1, Lanes) * LaneHeight + 2 * Padding;

        /// <summary>The height depends on it</summary>
        public int Lanes => GetLanes().Select(x => x.Lane + 1).DefaultIfEmpty(0).Max();

        protected override bool IsSegment => true;
        protected override string AddText => vm.Begin is null ? "Begin  I" : "End  O";

        protected override void Add()
        {
            var time = ToTime(timeline.Position);
            if (vm.Begin is null) vm.BeginSegment(time);
            else vm.EndSegment(time);
        }

        private List<(TimeNote Note, int Lane)> GetLanes()
        {
            var ends = new List<TimeSpan>();
            var result = new List<(TimeNote, int)>();
            foreach (var note in Notes)
            {
                var lane = ends.FindIndex(x => x <= note.Start);
                if (lane < 0)
                {
                    lane = ends.Count;
                    ends.Add(default);
                }
                ends[lane] = note.End!.Value;
                result.Add((note, lane));
            }
            return result;
        }

        private Rect GetBar(TimeNote note, int lane, double top, TimelineScale scale)
        {
            var left = ToX(scale, note.Start);
            return new Rect(left, top + Padding + lane * LaneHeight, Math.Max(2, ToX(scale, note.End!.Value) - left - 1), LaneHeight - 2);
        }

        public override void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            foreach (var (note, lane) in GetLanes())
            {
                var bar = GetBar(note, lane, area.Top, scale);
                if (bar.Right < 0 || bar.Left > area.Width) continue;
                var isSelected = ReferenceEquals(note, vm.Selected);
                var color = NoteColors.Get(note.Color);
                if (isSelected)
                {
                    using var opacity = context.PushOpacity(0.1);
                    context.FillRectangle(color, GetAllRows(area, bar.Left, bar.Right));
                }
                context.DrawRectangle(NoteColors.GetFill(note.Color), isSelected ? new Pen(color, 2) : null, isSelected ? bar.Deflate(1) : bar, 3, 3);
                var left = Math.Max(0, bar.Left) + 7;
                if (bar.Right - left < 12) continue;
                var text = CreateText(note.Name, Palette.Text, bar.Right - left - 4);
                context.DrawText(text, new Point(left, bar.Center.Y - text.Height / 2));
            }

            // Its end is where the playhead is
            if (vm.Begin is TimeSpan begin)
            {
                var (first, last) = (ToX(scale, begin), scale.ToX(timeline.Position));
                DrawNew(context, new Rect(Math.Min(first, last), area.Top + Padding, Math.Abs(last - first), LaneHeight - 2));
            }
        }

        public static void DrawNew(DrawingContext context, Rect bar)
            => context.DrawRectangle(Palette.WithAlpha(25), new Pen(Palette.Text, 1, new DashStyle([4, 3], 0)), bar.WithWidth(Math.Max(2, bar.Width)).Deflate(0.5), 3, 3);

        protected override (TimeNote, NotePart)? Find(TimelinePointer pointer)
        {
            var point = pointer.RowPoint;
            foreach (var (note, lane) in GetLanes())
            {
                var bar = GetBar(note, lane, 0, pointer.Scale);
                if (point.X < bar.Left || point.X > bar.Right || point.Y < bar.Top || point.Y > bar.Bottom) continue;
                var edge = Math.Min(EdgeWidth, bar.Width / 4);
                return (note, point.X <= bar.Left + edge ? NotePart.Start : point.X >= bar.Right - edge ? NotePart.End : NotePart.Whole);
            }
            return null;
        }

        public override ITimelineDrag? Press(TimelinePointer pointer)
            => base.Press(pointer) ?? (vm.CanEdit ? new NewSegmentDrag(vm, timeline, pointer, new Rect(0, Padding, 0, LaneHeight - 2)) : null);
    }

    internal class MarkerRow(NotesViewModel vm, ITimeline timeline)
        : NoteRow(vm, timeline, "Markers", "Marks the time of the playhead (M)")
    {
        private const double FlagWidth = 11;

        public override double Height => 26;
        protected override bool IsSegment => false;
        protected override string AddText => "Add  M";

        protected override void Add() => vm.AddMarker(ToTime(timeline.Position));

        public override void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            var notes = Notes.ToArray();
            for (int i = 0; i < notes.Length; i++)
            {
                var x = Math.Round(ToX(scale, notes[i].Start)) + 0.5;
                if (x < -200 || x > area.Width) continue;
                var isSelected = ReferenceEquals(notes[i], vm.Selected);
                var color = NoteColors.Get(notes[i].Color);
                using (context.PushOpacity(isSelected ? 1 : 0.45)) context.DrawLine(new Pen(color), new Point(x, area.Top), GetAllRows(area, x, x).BottomLeft);
                DrawFlag(context, new Point(x, area.Top + 5), color);
                var end = i + 1 < notes.Length ? ToX(scale, notes[i + 1].Start) : area.Width;
                var left = x + FlagWidth + 4;
                if (end - left < 12) continue;
                var text = CreateText(notes[i].Name, isSelected ? Palette.Text : color, end - left - 4);
                context.DrawText(text, new Point(left, area.Center.Y - text.Height / 2));
            }
        }

        /// <param name="point">The upper end of its line</param>
        public static void DrawFlag(DrawingContext context, Point point, IBrush color)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(point, true);
                g.LineTo(point + new Point(FlagWidth, 0));
                g.LineTo(point + new Point(FlagWidth - 3, 4));
                g.LineTo(point + new Point(FlagWidth, 8));
                g.LineTo(point + new Point(0, 8));
                g.EndFigure(true);
            }
            context.DrawGeometry(color, null, geometry);
        }

        // The nearest one, also slightly to the left of its line
        protected override (TimeNote, NotePart)? Find(TimelinePointer pointer)
        {
            var found = Notes.Select(x => (Note: x, Distance: pointer.Point.X - ToX(pointer.Scale, x.Start))).Where(x => x.Distance is >= -3 and <= FlagWidth + 2).ToArray();
            return found.Length == 0 ? null : (found.MinBy(x => Math.Abs(x.Distance)).Note, NotePart.Whole);
        }
    }
}
