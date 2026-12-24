using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline
{
    /// <summary>The names, switches and values to the left of the tracks</summary>
    internal class TimelineHeader : StackPanel
    {
        private readonly MainViewModel vm;
        private readonly LayerOrder order;
        private readonly List<Action> refreshActions = [];

        // The layer that can be dragged since the mouse was pressed
        private Layer? pressedLayer;
        private Point pressed;

        public TimelineHeader(MainViewModel vm, LayerOrder order)
        {
            this.order = order;
            this.vm = vm;
            Background = Palette.Background;
        }

        public void Rebuild()
        {
            Children.Clear();
            refreshActions.Clear();
            foreach (var (layer, property) in vm.Timeline.GetRows())
            {
                DockPanel row = property is null ? CreateLayer(layer) : CreateProperty(layer, property);
                Children.Add(new Border
                {
                    Height = Track.RowHeight,
                    BorderBrush = Palette.Border,
                    BorderThickness = new(0, 0, 0, 1),
                    Child = row,
                });
            }
            Refresh();
        }

        /// <summary>Updates the values without creating new controls.</summary>
        public void Refresh()
        {
            foreach (var refresh in refreshActions) refresh();
        }

        private DockPanel CreateLayer(Layer layer)
        {
            var visibility = Palette.CreateButton("●", "Show or hide the layer", () => vm.Layers.ToggleVisibility(layer));
            var expander = Palette.CreateButton(layer.IsExpanded ? "▾" : "▸", "Show or hide the properties", () => vm.Layers.ToggleExpanded(layer));

            var name = new TextBlock
            {
                Text = layer.Name,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = Palette.Text,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var panel = new DockPanel { Background = Brushes.Transparent, Children = { visibility, expander, name } };
            panel.PointerPressed += (_, e) =>
            {
                vm.Layers.Select(layer);
                pressedLayer = e.ClickCount == 1 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? layer : null;
                pressed = e.GetPosition(this);
                if (e.ClickCount == 2) Rename(panel, name, layer);
            };

            refreshActions.Add(() =>
            {
                visibility.Foreground = layer.IsVisible ? Palette.Text : Palette.Border;
                panel.Background = layer == vm.Layers.Selected ? Palette.Selected : Brushes.Transparent;
            });
            return panel;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var y = e.GetPosition(this).Y;
            if (pressedLayer is not null && Math.Abs(y - pressed.Y) >= LayerOrder.DragThreshold)
            {
                order.Start(pressedLayer);
                pressedLayer = null;
            }
            order.Move(y);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            pressedLayer = null;
            order.Drop();
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            pressedLayer = null;
            order.Cancel();
        }

        private void Rename(DockPanel panel, TextBlock name, Layer layer)
        {
            var box = new TextBox { Text = layer.Name, FontSize = 12, MinHeight = 0, Padding = new(3, 0), VerticalContentAlignment = VerticalAlignment.Center };
            var isCancelled = false;
            box.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                isCancelled = e.Key == Key.Escape;
                e.Handled = true;
                TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            };
            box.LostFocus += (_, _) =>
            {
                panel.Children.Remove(box);
                name.IsVisible = true;
                if (!isCancelled) vm.Layers.Rename(layer, box.Text ?? "");
            };

            name.IsVisible = false;
            panel.Children.Add(box);
            box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
            box.Focus();
            box.SelectAll();
        }

        private AnimatedPropertyRow CreateProperty(Layer layer, AnimatedProperty property)
        {
            var row = new AnimatedPropertyRow(vm, layer, property) { Margin = new(24, 0, 0, 0) };
            refreshActions.Add(row.Refresh);
            return row;
        }
    }
}
