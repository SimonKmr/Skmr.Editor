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
                Children = { Palette.CreateTitle("Add element") },
            };

            foreach (var name in ElementFactory.Names)
            {
                var button = Palette.CreateButton(name, null, () => vm.AddElement(name));
                button.Background = Palette.Item;
                button.Margin = new Thickness(8, 0, 8, 5);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                panel.Children.Add(button);
            }

            Background = Palette.Background;
            Content = new ScrollViewer { Content = panel };
        }
    }
}
