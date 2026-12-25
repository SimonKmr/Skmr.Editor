using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;

namespace Skmr.Editor.MotionGraphics.UI.Views.Files
{
    /// <summary>The upper part of a page: name and details of the file, the tools of the page, and whether it belongs to the project</summary>
    internal class FileHeader : UserControl
    {
        private readonly FilesViewModel vm;
        private readonly TextBlock details = new() { FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(8, 0, 8, 8) };

        public FileHeader(FilesViewModel vm, FileDetailsViewModel metadata, params Control[] tools)
        {
            this.vm = vm;
            var name = Palette.CreateTitle("");
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var project = Palette.CreateButton("", null, () =>
            {
                if (vm.Opened is not { } file) return;
                if (vm.IsInProject(file)) vm.Remove(file);
                else vm.Add([file.Path]);
            });
            project.Background = Palette.Item;

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(8), Children = { project, DetailsView.CreateButton(metadata) } };
            bar.Children.InsertRange(0, tools);

            Background = Palette.Background;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    new StackPanel { Children = { name, details } }.Col(0),
                    bar.Col(1),
                },
            };

            void Update()
            {
                if (vm.Opened is not { } file) return;
                name.Text = file.Name;
                var isInProject = vm.IsInProject(file);
                project.Content = isInProject ? "Remove from project" : "Add to project";
                ToolTip.SetTip(project, isInProject ? "The file is not deleted (Delete)" : "It is saved with the project where the file is");
            }
            vm.OpenedChanged += Update;
            vm.ListChanged += Update;
            Update();
        }

        /// <param name="format">null while it is not known</param>
        public void SetDetails(string? format) => details.Text = format is null ? vm.Opened?.Path : $"{format}   {vm.Opened?.Path}";
    }
}
