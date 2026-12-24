using Avalonia.Controls;
using Avalonia.Markup.Declarative;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>
    /// Everything to design the composition: its format, the available elements and the properties of the selected layer.
    /// </summary>
    internal class MotionGraphicsControl : UserControl
    {
        public MotionGraphicsControl(MainViewModel vm)
        {
            Background = Palette.Border;
            Content = new Grid
            {
                // The properties are the only part whose length changes, they scroll in the remaining space
                RowDefinitions = new RowDefinitions("Auto,1,Auto,1,*"),
                Children =
                {
                    new CompositionControl(vm.Document) { Background = Palette.Background, Padding = new(0, 0, 0, 6) }.Row(0),
                    new ElementListControl(vm).Row(2),
                    new ElementControl(vm).Row(4),
                },
            };
        }
    }
}
