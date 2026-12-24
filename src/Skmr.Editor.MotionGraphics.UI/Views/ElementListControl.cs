using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Adds elements to the composition.</summary>
    internal class ElementListControl : UserControl
    {
        public ElementListControl(MainViewModel vm)
        {
            var panel = new StackPanel
            {
                Children = { new Label { Content = "Add element", FontSize = 12, Foreground = Palette.DimText } },
            };

            foreach (var name in ElementFactory.Names)
            {
                var button = Palette.CreateButton(name, null, () => vm.AddLayer(name));
                button.Background = Palette.Item;
                button.Margin = new Thickness(5, 0, 5, 5);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                panel.Children.Add(button);
            }

            Background = Palette.Background;
            Content = new ScrollViewer { Content = panel };
        }
    }
}
