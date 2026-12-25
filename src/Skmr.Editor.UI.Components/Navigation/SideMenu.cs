using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.UI.Components.Navigation
{
    /// <param name="Icon">Lines in a square with a size of 20</param>
    /// <param name="IsSeparated">A line below it separates it from the following ones</param>
    public record SideMenuItem<T>(T Value, string Name, string Icon, string? ToolTip = null, bool IsSeparated = false);

    /// <summary>The narrow menu at the left side of a window that switches between the areas of a program.</summary>
    public class SideMenu<T> : UserControl where T : struct
    {
        public const double MenuWidth = 68;

        private readonly List<Action<T?>> updates = [];

        /// <param name="choose">Also called for the item that is already open</param>
        public SideMenu(IReadOnlyList<SideMenuItem<T>> items, Action<T> choose)
        {
            var list = new StackPanel();
            foreach (var item in items)
            {
                list.Children.Add(CreateButton(item, choose));
                if (item.IsSeparated) list.Children.Add(new Border { Height = 1, Margin = new(12, 4), Background = Palette.Border });
            }

            Width = MenuWidth;
            Background = Palette.Background;
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = list };
            Show(null);
        }

        /// <summary>Marks the item that is open.</summary>
        /// <param name="open">null for none of them</param>
        public void Show(T? open)
        {
            foreach (var update in updates) update(open);
        }

        private Border CreateButton(SideMenuItem<T> item, Action<T> choose)
        {
            var icon = new Path
            {
                Data = Geometry.Parse("M0,0 M20,20 " + item.Icon),
                Width = 20,
                Height = 20,
                StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var text = new TextBlock { Text = item.Name, FontSize = 9, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            var button = new Border
            {
                MinHeight = 52,
                Padding = new(0, 6),
                Background = Brushes.Transparent,
                BorderThickness = new(2, 0, 0, 0),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { icon, text } },
            };
            Avalonia.Controls.ToolTip.SetTip(button, item.ToolTip);
            button.PointerPressed += (_, e) =>
            {
                choose(item.Value);
                e.Handled = true;
            };

            updates.Add(open =>
            {
                var isOpen = Equals(open, item.Value);
                icon.Stroke = text.Foreground = isOpen ? Palette.Text : Palette.DimText;
                button.BorderBrush = isOpen ? Palette.Accent : Brushes.Transparent;
                button.Background = isOpen ? Palette.Item : Brushes.Transparent;
            });
            return button;
        }
    }
}
