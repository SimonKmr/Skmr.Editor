using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using System;

namespace Skmr.Editor.UI.Components.Controls
{
    /// <summary>Changes a name where it is shown. Enter or a click somewhere else applies it, Escape keeps the old one.</summary>
    public static class NameBox
    {
        /// <param name="name">Hidden until the text box is closed, which takes its place</param>
        /// <param name="complete">Receives the new name</param>
        public static void Open(Control name, string text, Action<string> complete)
        {
            if (!name.IsVisible || name.Parent is not Panel panel) return;
            var box = new TextBox { Text = text, FontSize = 12, MinHeight = 0, Height = 22, Padding = new(3, 0), VerticalContentAlignment = VerticalAlignment.Center };
            var isCancelled = false;
            box.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                isCancelled = e.Key == Key.Escape;
                e.Handled = true;
                TopLevel.GetTopLevel(panel)?.FocusManager?.ClearFocus();
            };
            box.LostFocus += (_, _) =>
            {
                panel.Children.Remove(box);
                name.IsVisible = true;
                if (!isCancelled) complete(box.Text ?? "");
            };
            box.AttachedToVisualTree += (_, _) =>
            {
                box.Focus();
                box.SelectAll();
            };
            name.IsVisible = false;
            panel.Children.Insert(panel.Children.IndexOf(name) + 1, box);
        }
    }
}
