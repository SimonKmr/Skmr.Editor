using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Timeline;
using Track = Skmr.Editor.MotionGraphics.UI.Views.Timeline.Track;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    internal class TimelineControl : UserControl
    {
        private const double HeaderWidth = 390;

        private readonly MainViewModel vm;
        private readonly TimelineScale scale = new();
        private readonly TextBlock time;
        private readonly Ruler ruler;
        private readonly TimelineHeader header;
        private readonly Track track;
        private readonly Slider zoom;
        private readonly ScrollBar scrollBar;
        private bool isUpdating;

        public TimelineControl(MainViewModel vm)
        {
            this.vm = vm;

            time = new TextBlock
            {
                Foreground = Palette.Accent,
                FontSize = 14,
                Margin = new(8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ruler = new Ruler(vm, scale);
            var order = new LayerOrder(vm);
            header = new TimelineHeader(vm, order);
            track = new Track(vm, scale, order);

            zoom = new Slider { Minimum = 0, Maximum = 1, Width = 140, Margin = new(6, -24, 6, -8), Focusable = false, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(zoom, "Zoom (Alt + mouse wheel)");
            zoom.PropertyChanged += (_, e) =>
            {
                if (e.Property == RangeBase.ValueProperty && !isUpdating) scale.SetZoom(zoom.Value, scale.ToX(vm.Playback.CurrentFrame));
            };

            scrollBar = new ScrollBar { Orientation = Orientation.Horizontal, AllowAutoHide = false };
            scrollBar.PropertyChanged += (_, e) =>
            {
                if (e.Property == RangeBase.ValueProperty && !isUpdating) scale.ScrollTo(scrollBar.Value);
            };

            var rows = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = CreateGrid().With(header.Col(0), track.Col(1), order.Col(0).ColSpan(2)),
            };
            // The empty area below the rows also belongs to the track
            rows.SizeChanged += (_, e) => track.MinHeight = e.NewSize.Height;
            ruler.SizeChanged += (_, _) => UpdateScale();

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new(4, 0),
                Children =
                {
                    Palette.CreateButton("▲", "Bring the layer forward", () => vm.Layers.Move(-1)),
                    Palette.CreateButton("▼", "Send the layer backward", () => vm.Layers.Move(1)),
                    Palette.CreateButton("Duplicate", "Duplicate the layer (Ctrl+D)", vm.Layers.Duplicate),
                    Palette.CreateButton("Delete", "Delete the layer", vm.Layers.Delete),
                    zoom,
                },
            };

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("26,*,28"),
                Children =
                {
                    CreateGrid().With(time.Col(0), ruler.Col(1)).Row(0),
                    rows.Row(1),
                    CreateGrid().With(buttons.Col(0), scrollBar.Col(1)).Row(2),
                },
            };

            scale.Changed += OnScaleChanged;
            vm.Document.Changed += OnChanged;
            OnChanged(Change.All);
        }

        private static Grid CreateGrid() => new() { ColumnDefinitions = new ColumnDefinitions($"{HeaderWidth},*") };

        private void UpdateScale() => scale.Resize(ruler.Bounds.Width, vm.Document.Project.Length);

        private void OnChanged(Change change)
        {
            if (change.HasFlag(Change.Structure)) header.Rebuild();
            else header.Refresh();

            UpdateScale();
            if (change.HasFlag(Change.Frame)) scale.ScrollIntoView(vm.Playback.CurrentFrame);

            time.Text = $"{Ruler.FormatTime(vm.Playback.CurrentFrame, vm.Document.Project.Fps)}   {vm.Playback.CurrentFrame}";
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
