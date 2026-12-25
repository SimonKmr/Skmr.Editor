using Avalonia;
using Avalonia.Controls;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Adds elements and other motion graphics to the composition.</summary>
    internal class ElementListControl : UserControl
    {
        public ElementListControl(MainViewModel vm)
        {
            var elements = CreateList();
            foreach (var name in ElementFactory.Names) elements.Children.Add(CreateButton(name, null, () => vm.AddElement(name)));

            var graphics = CreateList();
            var graphicPanel = new StackPanel { Children = { Palette.CreateTitle("Add motion graphic"), graphics } };

            Background = Palette.Background;
            Content = new StackPanel { Children = { Palette.CreateTitle("Add element"), elements, graphicPanel } };

            string[] shown = [];
            void Update()
            {
                var names = vm.Compositions.Insertable.Select(x => x.Name).ToArray();
                if (names.SequenceEqual(shown)) return;
                shown = names;
                graphics.Children.Clear();
                foreach (var name in names)
                {
                    var button = CreateButton(name, "Adds it at the playhead, it can be used several times", () => vm.AddGraphic(name));
                    button.Foreground = Palette.GraphicAccent;
                    graphics.Children.Add(button);
                }
                graphicPanel.IsVisible = names.Length > 0;
            }
            vm.Document.Changed += change =>
            {
                if (change.HasFlag(Change.Structure)) Update();
            };
            graphicPanel.IsVisible = false;
            Update();
        }

        private static WrapPanel CreateList() => new() { Margin = new Thickness(8, 0, 3, 3) };

        private static Button CreateButton(string name, string? toolTip, Action click)
        {
            var button = Palette.CreateButton(name, toolTip, click);
            button.Background = Palette.Item;
            button.Margin = new Thickness(0, 0, 5, 5);
            return button;
        }
    }
}
