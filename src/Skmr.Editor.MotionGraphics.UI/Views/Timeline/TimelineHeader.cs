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
        private readonly List<Action> refreshActions = [];

        public TimelineHeader(MainViewModel vm)
        {
            this.vm = vm;
            Background = Palette.Background;
        }

        public void Rebuild()
        {
            Children.Clear();
            refreshActions.Clear();
            foreach (var (layer, property) in vm.GetRows())
            {
                var row = property is null ? CreateLayer(layer) : CreateProperty(layer, property);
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
            var visibility = Palette.CreateButton("●", "Show or hide the layer", () => vm.ToggleVisibility(layer));
            var expander = Palette.CreateButton(layer.IsExpanded ? "▾" : "▸", "Show or hide the properties", () => vm.ToggleExpanded(layer));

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
                vm.SelectLayer(layer);
                if (e.ClickCount == 2) Rename(panel, name, layer);
            };

            refreshActions.Add(() =>
            {
                visibility.Foreground = layer.IsVisible ? Palette.Text : Palette.Border;
                panel.Background = layer == vm.SelectedLayer ? Palette.Selected : Brushes.Transparent;
            });
            return panel;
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
                if (!isCancelled) vm.RenameLayer(layer, box.Text ?? "");
            };

            name.IsVisible = false;
            panel.Children.Add(box);
            box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
            box.Focus();
            box.SelectAll();
        }

        private DockPanel CreateProperty(Layer layer, AnimatedProperty property)
        {
            var stopwatch = Palette.CreateButton("◷", "Animate this property", () => vm.ToggleAnimation(property));
            stopwatch.Margin = new Thickness(26, 0, 0, 0);

            var previous = Palette.CreateButton("◂", "Previous keyframe", () => vm.GoToNextKeyframe(property, false));
            var toggle = Palette.CreateButton("◆", "Add or remove a keyframe", () => vm.ToggleKeyframe(property, vm.CurrentFrame));
            var next = Palette.CreateButton("▸", "Next keyframe", () => vm.GoToNextKeyframe(property, true));
            var navigation = new StackPanel { Orientation = Orientation.Horizontal, Children = { previous, toggle, next } };
            DockPanel.SetDock(navigation, Dock.Right);

            var editor = new ValueEditor(vm, property, isCompact: true) { Margin = new(4, 0) };
            DockPanel.SetDock(editor, Dock.Right);

            var panel = new DockPanel
            {
                Background = Brushes.Transparent,
                Children =
                {
                    stopwatch,
                    navigation,
                    editor,
                    new TextBlock
                    {
                        Text = property.Name,
                        FontSize = 11,
                        Foreground = Palette.DimText,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                },
            };
            panel.PointerPressed += (_, _) =>
            {
                vm.SelectLayer(layer);
                if (property.IsAnimated) vm.SelectKeyframes(property.Keyframes);
            };

            refreshActions.Add(() =>
            {
                stopwatch.Foreground = property.IsAnimated ? Palette.Accent : Palette.DimText;
                toggle.Foreground = property.GetKeyframe(vm.CurrentFrame) is not null ? Palette.Accent : Palette.DimText;
                // Keeps the place, so that the values stay aligned
                navigation.Opacity = property.IsAnimated ? 1 : 0;
                navigation.IsHitTestVisible = property.IsAnimated;
                editor.Refresh();
            });
            return panel;
        }
    }
}
