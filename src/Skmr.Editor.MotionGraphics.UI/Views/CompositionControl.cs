using Avalonia.Controls;
using Avalonia.Layout;
using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Size, frame rate and length, and what a motion graphic is the template for</summary>
    internal class CompositionControl : UserControl
    {
        public CompositionControl(DocumentViewModel document, CompositionsViewModel compositions)
        {
            var width = CreateBox(Project.MaximumSize);
            var height = CreateBox(Project.MaximumSize);
            var fps = CreateBox(1000);
            var length = CreateBox(Project.MaximumLength);

            foreach (var box in new[] { width, height, fps, length })
            {
                box.Completed += () =>
                {
                    var project = document.Project;
                    var format = ((int)width.Value, (int)height.Value, (int)fps.Value, (int)length.Value);
                    if (format != (project.Width, project.Height, project.Fps, project.Length)) document.SetFormat(format.Item1, format.Item2, format.Item3, format.Item4);
                };
            }

            var kinds = BlockKinds.All.Select(block =>
            {
                var button = Palette.CreateButton(block == BlockKinds.Picture ? "Picture" : block,
                    block == BlockKinds.Picture ? "All pictures in the script" : $"All headings that begin with {block} in the script",
                    () => compositions.SetUsedFor(block, !compositions.IsUsedFor(block)));
                button.FontSize = 11;
                return (Block: block, Button: button);
            }).ToArray();
            var kindList = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
            kindList.Children.AddRange(kinds.Select(x => x.Button));
            var template = new PropertyRow("Template for", kindList);
            ToolTip.SetTip(template, "What this is made from in the script. {text} and {picture} in the elements are replaced.");

            var title = Palette.CreateTitle("Composition");
            var lengthRow = new PropertyRow("Length in frames", length);
            Content = new StackPanel
            {
                Children =
                {
                    title,
                    new PropertyRow("Size", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Children = { width, height } }),
                    new PropertyRow("Frames per second", fps),
                    lengthRow,
                    template,
                },
            };

            void Update()
            {
                width.Value = document.Project.Width;
                height.Value = document.Project.Height;
                fps.Value = document.Project.Fps;
                length.Value = document.Project.Length;
                // The video ends with its last clip
                template.IsVisible = lengthRow.IsVisible = !compositions.IsVideo;
                title.Text = compositions.IsVideo ? "Video" : "Composition";
                foreach (var (block, button) in kinds)
                {
                    var isUsed = compositions.IsUsedFor(block);
                    button.Background = isUsed ? Palette.Accent : Palette.Item;
                    button.Foreground = isUsed ? Palette.Track : Palette.Text;
                }
            }
            document.Changed += change =>
            {
                if (change.HasFlag(Change.Structure)) Update();
            };
            Update();
        }

        private static NumberBox CreateBox(int maximum) => new() { Width = 60, IsInteger = true, Minimum = 1, Maximum = maximum };
    }
}
