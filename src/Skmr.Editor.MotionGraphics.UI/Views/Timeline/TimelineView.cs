using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Skmr.Editor.MotionGraphics.UI.Views.Element;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline
{
    /// <summary>
    /// Ruler, playhead, zoom and scrolling. What is inside is up to the <see cref="ITimeline"/>.
    /// </summary>
    internal class TimelineView : UserControl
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
        private bool isUpdating;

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
            var rows = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content };
            // The empty area below the rows also belongs to the track
            rows.SizeChanged += (_, e) => track.MinHeight = e.NewSize.Height;
            ruler.SizeChanged += (_, _) => UpdateScale();

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(4, 0) };
            bar.With(buttons).With(zoom);

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("26,*,28"),
                Children =
                {
                    CreateGrid().With(time.Col(0), ruler.Col(1)).Row(0),
                    rows.Row(1),
                    CreateGrid().With(bar.Col(0), scrollBar.Col(1)).Row(2),
                },
            };

            scale.Changed += OnScaleChanged;
            timeline.Changed += OnChanged;
            OnChanged(TimelineChange.All);
        }

        private Grid CreateGrid() => new() { ColumnDefinitions = new ColumnDefinitions($"{headerWidth},*") };

        private void UpdateScale() => scale.Resize(ruler.Bounds.Width, timeline.Length);

        private void OnChanged(TimelineChange change)
        {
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
        }
    }

    internal static class PanelExtensions
    {
        public static T With<T>(this T panel, params Control[] children) where T : Panel
        {
            panel.Children.AddRange(children);
            return panel;
        }
    }
}
