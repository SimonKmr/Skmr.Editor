using Avalonia.Controls;
using Avalonia.Markup.Declarative;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>
    /// Everything to design a composition: which one is edited, its format, the available elements and the properties of the selected layer.
    /// </summary>
    internal class MotionGraphicsControl : UserControl
    {
        public MotionGraphicsControl(MainViewModel vm)
        {
            Background = Palette.Background;
            Content = ElementControl.LimitWidth(new Grid
            {
                Background = Palette.Border,
                // The properties are the only part whose length changes, they scroll in the remaining space
                RowDefinitions = new RowDefinitions("Auto,Auto,1,Auto,1,*"),
                Children =
                {
                    new CompositionBar(vm.Document, vm.Compositions) { Background = Palette.Background }.Row(0),
                    new CompositionControl(vm.Document, vm.Compositions) { Background = Palette.Background, Padding = new(0, 0, ElementControl.ScrollBarWidth, 6) }.Row(1),
                    new ElementListControl(vm).Row(3),
                    new ElementControl(vm).Row(5),
                },
            });
        }
    }
}
