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
        private readonly (int Start, int End) selection;

        public bool IsOpen { get; private set; } = true;
        public string Text => box.Text ?? "";

        /// <summary>The next key replaces it. Both are the same where the caret is</summary>
        public (int Start, int End) Selection => box.IsFocused ? (box.SelectionStart, box.SelectionEnd) : selection;

        /// <param name="name">Hidden until the text box is closed, which takes its place</param>
        /// <param name="complete">Receives the new name</param>
        /// <param name="selection">null for the whole text</param>
        /// <returns>null if it is already open</returns>
        public static NameBox? Open(Control name, string text, Action<string> complete, (int Start, int End)? selection = null)
            => name.IsVisible && name.Parent is Panel panel ? new(name, panel, text, complete, selection ?? (0, text.Length)) : null;

        private NameBox(Control name, Panel panel, string text, Action<string> complete, (int Start, int End) selection)
        {
            (this.name, this.panel, this.complete, this.selection) = (name, panel, complete, selection);
            box = new TextBox { Text = text, FontSize = 12, MinHeight = 0, Height = 22, Padding = new(3, 0), VerticalContentAlignment = VerticalAlignment.Center };
            box.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                e.Handled = true;
                Close(e.Key == Key.Enter);
            };
            box.LostFocus += (_, _) => Close(true);
            // Another box closes when it loses the focus. What this changes is not possible while this one is still being added
            box.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(Focus, DispatcherPriority.Send);
            name.IsVisible = false;
            panel.Children.Insert(panel.Children.IndexOf(name) + 1, box);
        }

        private void Focus()
        {
            if (!IsOpen) return;
            box.Focus();
            // The box that was closed can have replaced everything here
            if (!IsOpen) return;
            box.CaretIndex = selection.End;
            (box.SelectionStart, box.SelectionEnd) = selection;
        }

        /// <param name="isApplied">Otherwise the old name stays</param>
        public void Close(bool isApplied)
        {
            if (!IsOpen) return;
            IsOpen = false;
            // The controls around it can not change while they are being removed from the window
            if (box.IsAttachedToVisualTree()) Complete();
            else Dispatcher.UIThread.Post(Complete);

            void Complete()
            {
                Remove();
                if (isApplied) complete(Text);
            }
        }

        private void Remove()
        {
            if (box.IsFocused) TopLevel.GetTopLevel(panel)?.FocusManager?.ClearFocus();
            panel.Children.Remove(box);
            name.IsVisible = true;
        }
    }
}
