using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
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
                RowDefinitions = new RowDefinitions("Auto,Auto,1,Auto,1,*"),
                Children =
                {
                    CreateTemplateBar(vm).Row(0),
                    new CompositionControl(vm.Document) { Background = Palette.Background, Padding = new(0, 0, 0, 6) }.Row(1),
                    new ElementListControl(vm).Row(3),
                    new ElementControl(vm).Row(5),
                },
            };
        }

        /// <summary>Only visible while a template is edited instead of the video.</summary>
        private static Border CreateTemplateBar(MainViewModel vm)
        {
            var name = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var done = Palette.CreateButton("Done", "Back to the script", () => vm.Open(Area.Import));
            done.Background = Palette.Item;
            var bar = new Border
            {
                Background = Palette.Selected,
                Padding = new(8, 6),
                Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { name.Col(0), done.Col(1) } },
            };
            ToolTip.SetTip(name, "Changes apply to all blocks that use this template. {text} and {picture} are replaced.");

            void Update()
            {
                var project = vm.Document.Project;
                bar.IsVisible = project.Current != project.Main;
                name.Text = $"Template: {project.Current.Name}";
            }
            vm.Document.CompositionOpened += Update;
            vm.Document.Restored += _ => Update();
            Update();
            return bar;
        }
    }
}
