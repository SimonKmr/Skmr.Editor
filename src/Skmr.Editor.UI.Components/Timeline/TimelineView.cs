using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Skmr.Editor.UI.Components.Controls;
using System;

namespace Skmr.Editor.UI.Components.Timeline
{
    /// <summary>
    /// Ruler, playhead, zoom and scrolling. What is inside is up to the <see cref="ITimeline"/>.
    /// </summary>
    public class TimelineView : UserControl
    {
        private readonly ITimeline timeline;
        private readonly double headerWidth;
        private readonly TimelineScale scale = new();
        private readonly TextBlock time;
        private readonly Ruler ruler;
        private readonly TimelineHeader header;
        private readonly Track track;
        private readonly Slider zoom;
        private readonly ScrollBar scrollBar;
        private readonly ScrollViewer rows;
        private bool isUpdating;

        /// <summary>Height of the ruler, and of the bar below the rows</summary>
        public const double RulerHeight = 26;
        public const double BarHeight = 28;

        /// <summary>It was scrolled, zoomed or resized</summary>
        public event Action? ScaleChanged;

        /// <returns>Relative to this control, the headers can cover it</returns>
        public double GetX(double position) => headerWidth + scale.ToX(position);

        /// <param name="buttons">Shown below the headers</param>
        public TimelineView(ITimeline timeline, double headerWidth, params Control[] buttons)
        {
            this.timeline = timeline;
            this.headerWidth = headerWidth;

            time = new TextBlock
            {
                Foreground = Palette.Accent,
                FontSize = 14,
                Margin = new(8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ruler = new Ruler(timeline, scale);
            header = new TimelineHeader(timeline);
            track = new Track(timeline, scale);

            zoom = new Slider
            {
                Minimum = 0,
                Maximum = 1,
                Width = 140,
                Margin = new(6, 0),
                Focusable = false,
                VerticalAlignment = VerticalAlignment.Center,
                // The theme leaves much space around it, so that the lower part would be cut off in this narrow bar
                Resources =
                {
                    ["SliderPreContentMargin"] = new GridLength(4),
                    ["SliderPostContentMargin"] = new GridLength(4),
                    ["SliderHorizontalHeight"] = 24.0,
                    ["SliderHorizontalThumbWidth"] = 14.0,
                    ["SliderHorizontalThumbHeight"] = 14.0,
                },
            };
            ToolTip.SetTip(zoom, "Zoom (Alt + mouse wheel)");
            zoom.PropertyChanged += (_, e) =>
            {
                if (e.Property == RangeBase.ValueProperty && !isUpdating) scale.SetZoom(zoom.Value, scale.ToX(timeline.Position));
            };

            scrollBar = new ScrollBar { Orientation = Orientation.Horizontal, AllowAutoHide = false };
            scrollBar.PropertyChanged += (_, e) =>
            {
                if (e.Property == RangeBase.ValueProperty && !isUpdating) scale.ScrollTo(scrollBar.Value);
            };

            var content = CreateGrid().With(header.Col(0), track.Col(1));
            if (timeline.Overlay is Control overlay) content.Children.Add(overlay.Col(0).ColSpan(2));
            rows = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content };
            // The empty area below the rows also belongs to the track
            rows.SizeChanged += (_, e) => track.MinHeight = e.NewSize.Height;
            ruler.SizeChanged += (_, _) => UpdateScale();

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(4, 0) };
            bar.With(buttons).With(zoom);

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions($"{RulerHeight},*,{BarHeight}"),
                Children =
                {
                    CreateGrid().With(time.Col(0), ruler.Col(1)).Row(0),
                    rows.Row(1),
                    // Several buttons can need more space than the headers
                    new Grid { ColumnDefinitions = new ColumnDefinitions { new ColumnDefinition(GridLength.Auto) { MinWidth = headerWidth }, new ColumnDefinition(GridLength.Star) } }
                        .With(bar.Col(0), scrollBar.Col(1)).Row(2),
                },
            };

            scale.Changed += OnScaleChanged;
            timeline.Changed += OnChanged;
            OnChanged(TimelineChange.All);
        }

        /// <summary>Shows something that is dragged from another control while the mouse is above the rows.</summary>
        public void DragFromOutside(ITimelineDrag drag, PointerEventArgs e)
        {
            if (IsAboveRows(e)) track.MoveFromOutside(drag, e);
            else track.MoveFromOutside(null, e);
        }

        /// <summary>Completes the drag if the mouse is above the rows, otherwise it is cancelled.</summary>
        public void DropFromOutside(ITimelineDrag drag, PointerEventArgs e)
        {
            track.MoveFromOutside(null, e);
            if (IsAboveRows(e)) drag.Complete(e.KeyModifiers);
            else drag.Cancel();
        }

        public void CancelDragFromOutside() => track.CancelFromOutside();

        private bool IsAboveRows(PointerEventArgs e) => IsEffectivelyVisible && new Rect(rows.Bounds.Size).Contains(e.GetPosition(rows)) && e.GetPosition(track).X >= 0;

        private Grid CreateGrid() => new() { ColumnDefinitions = new ColumnDefinitions($"{headerWidth},*") };

        private void UpdateScale() => scale.Resize(ruler.Bounds.Width, timeline.VisibleLength);

        private void OnChanged(TimelineChange change)
        {
            if (change == TimelineChange.Cache)
            {
                ruler.InvalidateVisual();
                return;
            }
            if (change.HasFlag(TimelineChange.Rows)) header.Rebuild();
            else header.Refresh();

            UpdateScale();
            if (change.HasFlag(TimelineChange.Subject)) scale.SetZoom(0, 0);
            if (change.HasFlag(TimelineChange.Position)) scale.ScrollIntoView(timeline.Position);

            time.Text = timeline.Format(timeline.Position);
            ruler.InvalidateVisual();
            track.Update();
        }

        private void OnScaleChanged()
        {
            isUpdating = true;
            zoom.Value = scale.Zoom;
            scrollBar.Maximum = scale.MaximumStart;
            scrollBar.ViewportSize = scale.VisibleFrames;
            scrollBar.LargeChange = scale.VisibleFrames;
            scrollBar.Value = scale.Start;
            isUpdating = false;

            ruler.InvalidateVisual();
            track.InvalidateVisual();
            ScaleChanged?.Invoke();
        }
    }
}
