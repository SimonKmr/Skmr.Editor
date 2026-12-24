using Avalonia.Controls;
using Avalonia.Layout;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Size, frame rate and length of the video</summary>
    internal class CompositionControl : UserControl
    {
        public CompositionControl(DocumentViewModel document)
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

            Content = new StackPanel
            {
                Children =
                {
                    Palette.CreateTitle("Composition"),
                    new PropertyRow("Size", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Children = { width, height } }),
                    new PropertyRow("Frames per second", fps),
                    new PropertyRow("Length in frames", length),
                },
            };

            void Update()
            {
                width.Value = document.Project.Width;
                height.Value = document.Project.Height;
                fps.Value = document.Project.Fps;
                length.Value = document.Project.Length;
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
