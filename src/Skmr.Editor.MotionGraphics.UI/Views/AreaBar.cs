using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <param name="Icon">Lines in a square with a size of 20</param>
    /// <param name="Content">Shown while the area is open</param>
    /// <param name="IsFullSize">Replaces the preview and the timeline of the composition</param>
    internal record AreaItem(Area Area, string Name, string Icon, Control Content, bool IsFullSize = false);

    /// <summary>The narrow menu at the left side that switches between the areas.</summary>
    internal class AreaBar : StackPanel
    {
        public AreaBar(MainViewModel vm, IReadOnlyList<AreaItem> items)
        {
            Background = Palette.Background;

            var updates = new List<Action>();
            foreach (var item in items)
            {
                var icon = new Path
                {
                    Data = Geometry.Parse(item.Icon),
                    Width = 20,
                    Height = 20,
                    StrokeThickness = 1.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                var text = new TextBlock { Text = item.Name, FontSize = 9, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
                var button = new Border
                {
                    MinHeight = 52,
                    Padding = new Thickness(0, 6),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Child = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { icon, text } },
                };
                ToolTip.SetTip(button, $"{item.Name} (Ctrl+{(int)item.Area}), click again to close");
                button.PointerPressed += (_, e) =>
                {
                    vm.Toggle(item.Area);
                    e.Handled = true;
                };
                Children.Add(button);
                // The workspace belongs to the whole project, the areas below it are its tools
                if (item.Area == Area.Workspaces) Children.Add(new Border { Height = 1, Margin = new(12, 4), Background = Palette.Border });

                updates.Add(() =>
                {
                    var isOpen = vm.OpenArea == item.Area;
                    button.IsVisible = vm.IsAvailable(item.Area);
                    icon.Stroke = text.Foreground = isOpen ? Palette.Text : Palette.DimText;
                    button.BorderBrush = isOpen ? Palette.Accent : Brushes.Transparent;
                    button.Background = isOpen ? Palette.Item : Brushes.Transparent;
                });
            }

            void Update()
            {
                foreach (var update in updates) update();
            }
            vm.OpenAreaChanged += Update;
            vm.Workspaces.CurrentChanged += Update;
            Update();
        }
    }
}
