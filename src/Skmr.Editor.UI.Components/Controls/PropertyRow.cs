using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Skmr.Editor.UI.Components.Controls
{
    /// <summary>
    /// A name with an editor. Leaves the same space at both sides for further buttons, so that all rows are aligned.
    /// </summary>
    public class PropertyRow : DockPanel
    {
        public const double RowHeight = 24;

        protected StackPanel Left { get; } = new() { Width = 24, Orientation = Orientation.Horizontal };
        protected StackPanel Right { get; } = new() { Width = 72, Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

        public PropertyRow(string name, Control editor)
        {
            // Without a background only the text would react to the mouse
            Background = Brushes.Transparent;
            Height = RowHeight;

            editor.Margin = new(4, 0);
            editor.VerticalAlignment = VerticalAlignment.Center;

            SetDock(Right, Dock.Right);
            SetDock(editor, Dock.Right);
            Children.AddRange(
            [
                Left,
                Right,
                editor,
                new TextBlock
                {
                    Text = name,
                    FontSize = 11,
                    Foreground = Palette.DimText,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            ]);
        }
    }
}
