using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Composition
{
    /// <summary>A layer with its visible range</summary>
    internal class LayerRow : ITimelineRow
    {
        private const double EdgeWidth = 6;

        private readonly MainViewModel vm;
        private readonly LayerOrder order;
        private readonly DockPanel header;
        private readonly TextBlock name;
        private readonly Button visibility;

        // Where the mouse was pressed on the name, null if it does not move the layer
        private double? pressedY;

        public Layer Layer { get; }
        public double Height => PropertyRow.RowHeight;
        public Control Header => header;

        public LayerRow(MainViewModel vm, LayerOrder order, Layer layer)
        {
            this.vm = vm;
            this.order = order;
            Layer = layer;

            visibility = Palette.CreateButton("●", "Show or hide the layer", () => vm.Layers.ToggleVisibility(layer));
            var expander = Palette.CreateButton(layer.IsExpanded ? "▾" : "▸", "Show or hide the properties", () => vm.Layers.ToggleExpanded(layer));
            name = new TextBlock
            {
                Text = layer.Name,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = Palette.Text,
                VerticalAlignment = VerticalAlignment.Center,
            };
            header = new DockPanel { Background = Brushes.Transparent, Children = { visibility, expander, name } };
            header.PointerPressed += OnHeaderPressed;
            header.PointerMoved += OnHeaderMoved;
            header.PointerReleased += (_, _) =>
            {
                pressedY = null;
                order.Drop();
            };
            header.PointerCaptureLost += (_, _) =>
            {
                pressedY = null;
                order.Cancel();
            };
        }

        public void Refresh()
        {
            visibility.Foreground = Layer.IsVisible ? Palette.Text : Palette.Border;
            header.Background = Layer == vm.Layers.Selected ? Palette.Selected : Brushes.Transparent;
        }

        #region Header

        private void OnHeaderPressed(object? sender, PointerPressedEventArgs e)
        {
            vm.Layers.Select(Layer);
            pressedY = e.ClickCount == 1 && e.GetCurrentPoint(header).Properties.IsLeftButtonPressed ? e.GetPosition(order).Y : null;
            if (e.ClickCount == 2) Rename();
        }

        private void OnHeaderMoved(object? sender, PointerEventArgs e)
        {
            var y = e.GetPosition(order).Y;
            if (pressedY is double pressed && Math.Abs(y - pressed) >= LayerOrder.DragThreshold)
            {
                order.Start(Layer);
                pressedY = null;
            }
            order.Move(y);
        }

        private void Rename()
        {
            var box = new TextBox { Text = Layer.Name, FontSize = 12, MinHeight = 0, Padding = new(3, 0), VerticalContentAlignment = VerticalAlignment.Center };
            var isCancelled = false;
            box.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                isCancelled = e.Key == Key.Escape;
                e.Handled = true;
                TopLevel.GetTopLevel(header)?.FocusManager?.ClearFocus();
            };
            box.LostFocus += (_, _) =>
            {
                header.Children.Remove(box);
                name.IsVisible = true;
                if (!isCancelled) vm.Layers.Rename(Layer, box.Text ?? "");
            };

            name.IsVisible = false;
            header.Children.Add(box);
            box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
            box.Focus();
            box.SelectAll();
        }

        #endregion

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            var isSelected = Layer == vm.Layers.Selected;
            if (isSelected) context.FillRectangle(Palette.Background, area);

            var bar = GetBar(scale).Translate(new Vector(0, area.Top));
            using (context.PushOpacity(Layer.IsVisible ? 1 : 0.35))
            {
                var isGraphic = Layer.Element is Graphic;
                context.FillRectangle(isGraphic ? isSelected ? Palette.GraphicAccent : Palette.Graphic : isSelected ? Palette.Accent : Palette.Layer, bar, 3);
                if (Layer.Element is Graphic graphic && bar.Width > 20)
                {
                    using var clip = context.PushClip(bar);
                    var text = new FormattedText(graphic.Composition, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, isSelected ? Palette.Track : Palette.Text);
                    context.DrawText(text, new Point(bar.Left + 6, bar.Center.Y - text.Height / 2));
                }
                foreach (var frame in Layer.AnimatedProperties.SelectMany(x => x.Keyframes).Select(x => x.Frame).Distinct())
                {
                    context.DrawEllipse(Palette.Track, null, new Point(scale.ToX(frame), bar.Center.Y), 2, 2);
                }
            }
        }

        private Rect GetBar(TimelineScale scale)
        {
            var left = scale.ToX(Layer.Start);
            return new Rect(left, 4, Math.Max(2, scale.ToX(Layer.End) - left), Height - 8);
        }

        #region Mouse

        private LayerPart? GetPart(TimelinePointer pointer)
        {
            var x = pointer.Point.X;
            var bar = GetBar(pointer.Scale);
            if (x < bar.Left - EdgeWidth / 2 || x > bar.Right + EdgeWidth / 2) return null;

            // Short bars can still be moved
            var edge = Math.Min(EdgeWidth, bar.Width / 4);
            if (x <= bar.Left + edge) return LayerPart.Start;
            return x >= bar.Right - edge ? LayerPart.End : LayerPart.Whole;
        }

        public StandardCursorType? GetCursor(TimelinePointer pointer)
            => GetPart(pointer) is LayerPart.Start or LayerPart.End ? StandardCursorType.SizeWestEast : null;

        public ITimelineDrag? Press(TimelinePointer pointer)
        {
            vm.Layers.Select(Layer);
            return GetPart(pointer) is LayerPart part ? new LayerDrag(vm, order, Layer, part, pointer) : null;
        }

        public ContextMenu? CreateMenu(TimelinePointer pointer)
        {
            vm.Layers.Select(Layer);
            return null;
        }

        #endregion
    }
}
