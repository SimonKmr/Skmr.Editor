using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    internal static class Dialogs
    {
        /// <returns>Index of the pressed button, -1 when the window was closed</returns>
        public static async Task<int> Show(Window owner, string title, string text, params string[] buttons)
        {
            var result = -1;
            var window = new Window
            {
                Title = title,
                Width = 420,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Palette.Background,
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.AddRange(buttons.Select((name, i) =>
            {
                var button = new Button { Content = name };
                button.Click += (_, _) =>
                {
                    result = i;
                    window.Close();
                };
                return button;
            }));

            window.Content = new StackPanel
            {
                Margin = new(16),
                Spacing = 16,
                Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, row },
            };
            await window.ShowDialog(owner);
            return result;
        }
    }
}
