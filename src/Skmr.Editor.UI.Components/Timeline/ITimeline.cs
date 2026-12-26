using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.UI.Components.Timeline
{
    [Flags]
    public enum TimelineChange
    {
        /// <summary>The playhead moved</summary>
        Position = 1,
        /// <summary>The rows show something else, or the length changed</summary>
        Content = 2,
        /// <summary>There are other rows</summary>
        Rows = 4,
        /// <summary>Something else is shown, the zoom does not fit anymore</summary>
        Subject = 8,
        /// <summary>Only <see cref="ITimeline.CachedRanges"/> changed</summary>
        Cache = 16,
        All = Position | Content | Rows,
    }

    /// <summary>
    /// What a <see cref="TimelineView"/> shows. It only knows rows, so that every kind of row can be used in every timeline.
    /// Positions are whole numbers, each timeline decides how long one of them is.
    /// </summary>
    public interface ITimeline : ITimelineInput
    {
        int Length { get; }
        int PositionsPerSecond { get; }

        /// <summary>Can be longer to leave space for something new after the end</summary>
        int VisibleLength => Length;

        /// <summary>The playhead</summary>
        int Position { get; }
        IReadOnlyList<ITimelineRow> Rows { get; }

        /// <summary>What the playhead snaps to while it is dragged</summary>
        IEnumerable<int> SnapPositions => [];

        /// <summary>What is already rendered and can be played smoothly, marked with a green line</summary>
        IReadOnlyList<(int Start, int End)> CachedRanges => [];

        /// <summary>Lies above all rows and does not react to the mouse</summary>
        Control? Overlay => null;

        event Action<TimelineChange>? Changed;

        void GoTo(int position);

        /// <summary>The complete time</summary>
        string Format(int position);

        /// <summary>A position between two whole seconds</summary>
        /// <param name="position">Counted from the last whole second</param>
        string FormatPart(int position);
    }

    /// <summary>A row with its name to the left and its content along the time</summary>
    public interface ITimelineRow : ITimelineInput
    {
        double Height { get; }

        /// <summary>Always the same control</summary>
        Control Header { get; }

        /// <summary>Updates the values in the header.</summary>
        void Refresh();

        /// <summary>Its content also depends on the playhead. All others are not drawn again when only the playhead moves</summary>
        bool FollowsPlayhead => false;

        /// <param name="area">Of the row, the content is positioned with the scale</param>
        void Draw(DrawingContext context, Rect area, TimelineScale scale);
    }

    /// <summary>
    /// Mouse input. A row is asked first, what it does not use is passed to its timeline.
    /// </summary>
    public interface ITimelineInput
    {
        StandardCursorType? GetCursor(TimelinePointer pointer) => null;

        /// <summary>The left button was pressed.</summary>
        /// <returns>Receives the mouse until the button is released</returns>
        ITimelineDrag? Press(TimelinePointer pointer) => null;

        /// <summary>The mouse is above it and no button is pressed. Also asked when the content below the mouse changed.</summary>
        /// <returns>null if there is nothing to explain</returns>
        TimelineHover? Hover(TimelinePointer pointer) => null;

        /// <summary>The right button was pressed.</summary>
        ContextMenu? CreateMenu(TimelinePointer pointer) => null;
    }

    /// <summary>What is known about the time below the mouse, which is marked with a line</summary>
    /// <param name="Content">Shown in a window next to the line, it does not react to the mouse</param>
    /// <param name="Draw">Drawn above all rows</param>
    public record TimelineHover(Control Content, Action<DrawingContext>? Draw = null);

    /// <param name="Point">Relative to the first row</param>
    /// <param name="RowPoint">Relative to the row in which the mouse was found</param>
    public readonly record struct TimelinePointer(Point Point, Point RowPoint, TimelineScale Scale, KeyModifiers Modifiers, int ClickCount)
    {
        public int Position => (int)Math.Round(Scale.ToFrame(Point.X));
        public bool IsShift => Modifiers.HasFlag(KeyModifiers.Shift);

        /// <summary>Something is added to the selection</summary>
        public bool IsAdding => (Modifiers & (KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Meta)) != 0;
    }

    /// <summary>Something that is moved with the mouse, also across several rows</summary>
    public interface ITimelineDrag
    {
        /// <summary>Shown next to the mouse</summary>
        int? ShownPosition => null;

        void Move(TimelinePointer pointer);

        /// <summary>The button was released.</summary>
        void Complete(KeyModifiers modifiers);

        /// <summary>The mouse was taken away, for example by another window.</summary>
        void Cancel();

        /// <summary>Drawn above all rows</summary>
        void Draw(DrawingContext context) { }
    }
}
