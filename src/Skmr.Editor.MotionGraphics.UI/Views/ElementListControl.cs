using Avalonia;
using Avalonia.Controls;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Adds elements to the composition.</summary>
    internal class ElementListControl : UserControl
    {
        public ElementListControl(MainViewModel vm)
        {
            var buttons = new WrapPanel { Margin = new Thickness(8, 0, 3, 3) };

            foreach (var name in ElementFactory.Names)
            {
                var button = Palette.CreateButton(name, null, () => vm.AddElement(name));
                button.Background = Palette.Item;
                button.Margin = new Thickness(0, 0, 5, 5);
                buttons.Children.Add(button);
            }

            Background = Palette.Background;
            Content = new StackPanel { Children = { Palette.CreateTitle("Add element"), buttons } };
        }
    }
}
