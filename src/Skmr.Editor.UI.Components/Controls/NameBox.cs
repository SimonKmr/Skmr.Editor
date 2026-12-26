using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;

namespace Skmr.Editor.UI.Components.Controls
{
    /// <summary>Changes a name where it is shown. Enter or a click somewhere else applies it, Escape keeps the old one.</summary>
    public class NameBox
    {
        private readonly Control name;
        private readonly Panel panel;
        private readonly Action<string> complete;
        private readonly TextBox box;

        public bool IsOpen { get; private set; } = true;
        public string Text => box.Text ?? "";

        /// <param name="name">Hidden until the text box is closed, which takes its place</param>
        /// <param name="complete">Receives the new name</param>
        /// <param name="isContinued">The text was already changed. Otherwise the first key replaces it</param>
        /// <returns>null if it is already open</returns>
        public static NameBox? Open(Control name, string text, Action<string> complete, bool isContinued = false)
            => name.IsVisible && name.Parent is Panel panel ? new(name, panel, text, complete, isContinued) : null;

        private NameBox(Control name, Panel panel, string text, Action<string> complete, bool isContinued)
        {
            (this.name, this.panel, this.complete) = (name, panel, complete);
            box = new TextBox { Text = text, FontSize = 12, MinHeight = 0, Height = 22, Padding = new(3, 0), VerticalContentAlignment = VerticalAlignment.Center };
            box.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                e.Handled = true;
                Close(e.Key == Key.Enter);
            };
            box.LostFocus += (_, _) => Close(true);
            box.AttachedToVisualTree += (_, _) =>
            {
                box.Focus();
                if (isContinued) box.CaretIndex = text.Length;
                else box.SelectAll();
            };
            name.IsVisible = false;
            panel.Children.Insert(panel.Children.IndexOf(name) + 1, box);
        }

        /// <param name="isApplied">Otherwise the old name stays</param>
        public void Close(bool isApplied)
        {
            if (!IsOpen) return;
            IsOpen = false;
            // The controls around it can not change while they are being removed from the window
            if (box.IsAttachedToVisualTree()) Remove();
            else Dispatcher.UIThread.Post(Remove);
            if (isApplied) complete(Text);
        }

        private void Remove()
        {
            if (box.IsFocused) TopLevel.GetTopLevel(panel)?.FocusManager?.ClearFocus();
            panel.Children.Remove(box);
            name.IsVisible = true;
        }
    }
}
