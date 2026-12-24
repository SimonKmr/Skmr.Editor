using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Import;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.IO;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Import
{
    internal static class PanelParts
    {
        private const string None = "Nothing";

        public static TextBlock CreateText(string text, bool isDim = false) => new()
        {
            Text = text,
            FontSize = 12,
            LineHeight = 18,
            Foreground = isDim ? Palette.DimText : Palette.Text,
            TextWrapping = TextWrapping.Wrap,
        };

        public static StackPanel CreatePanel(string title, params Control[] children)
        {
            var heading = Palette.CreateTitle(title);
            heading.Margin = new(0, 0, 0, 4);
            heading.TextWrapping = TextWrapping.Wrap;
            return new StackPanel { Spacing = 10, Margin = new(14, 12), Children = { heading } }.With(children);
        }

        public static Button CreateButton(string text, string? toolTip, Action click)
        {
            var button = Palette.CreateButton(text, toolTip, click);
            button.Background = Palette.Item;
            button.HorizontalAlignment = HorizontalAlignment.Left;
            return button;
        }

        public static Grid CreateRow(string name, Control editor)
        {
            var text = CreateText(name, isDim: true);
            text.VerticalAlignment = VerticalAlignment.Center;
            return new Grid { ColumnDefinitions = new ColumnDefinitions("72,*"), Children = { text.Col(0), editor.Col(1) } };
        }

        public static string GetSize(string path)
        {
            var file = new FileInfo(path);
            return !file.Exists ? "The file does not exist anymore" : file.Length < 1024 * 1024 ? $"{Math.Max(1, file.Length / 1024)} KB" : $"{file.Length / 1024.0 / 1024:0.0} MB";
        }

        /// <param name="first">An additional choice at the beginning, for which null is passed</param>
        /// <param name="selected">Name of the template, empty for none, null for the first choice</param>
        public static ComboBox CreateTemplateList(Project project, string? first, string? selected, Action<string?> select)
        {
            string?[] values = [.. first is null ? Array.Empty<string?>() : [null], .. project.Templates.Select(x => x.Name), ""];
            var box = Palette.CreateComboBox();
            box.Width = double.NaN;
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
            box.ItemsSource = values.Select(x => x switch { null => first, "" => None, _ => x }).ToArray();
            // A template that does not exist anymore creates nothing as well
            var index = Array.IndexOf(values, selected);
            box.SelectedIndex = index < 0 ? values.Length - 1 : index;
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex >= 0) select(values[box.SelectedIndex]);
            };
            return box;
        }
    }

    /// <summary>Headings and pictures, from which motion graphics are made</summary>
    internal class GraphicPanel(MainViewModel vm) : IItemPanel
    {
        public Control? Create(ImportItem item)
        {
            if (item is not GraphicItem graphic) return null;

            var project = vm.Document.Project;
            var template = vm.Import.GetTemplate(graphic);
            var content = graphic.CreateContent();
            var panel = PanelParts.CreatePanel(graphic.Name);
            if (graphic is PictureItem picture) panel.Children.Add(PanelParts.CreateText($"{Path.GetFileName(picture.Path)}, {PanelParts.GetSize(picture.Path)}", isDim: true));

            if (template is null) panel.Children.Add(PanelParts.CreateText("No motion graphic is made from this.", isDim: true));
            else panel.Children.Add(new GraphicPreview(project, template, content));

            if (!vm.Import.CanChooseTemplate(graphic))
            {
                panel.Children.Add(PanelParts.CreateText("The template can be changed after the script is used.", isDim: true));
                return panel;
            }

            var standard = vm.Import.GetBlockTemplate(graphic.Block);
            var selected = vm.Import.HasOwnTemplate(graphic) ? project.ItemTemplates[graphic.Key] : null;
            panel.Children.Add(PanelParts.CreateRow("Template", PanelParts.CreateTemplateList(
                project, $"Default ({(standard == "" ? "Nothing" : standard)})", selected, x => vm.Import.SetTemplate(graphic, x))));
            if (template is null) return panel;

            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 }.With(
                PanelParts.CreateButton("Edit template", $"Changes all blocks that use \"{template.Name}\"", () => vm.EditTemplate(template, content)),
                PanelParts.CreateButton("Edit only this one", "Makes a copy of the template for this block", () =>
                {
                    if (vm.Import.CreateOwnTemplate(graphic) is Composition copy) vm.EditTemplate(copy, content);
                })));
            return panel;
        }
    }

    internal class PassagePanel : IItemPanel
    {
        private const double WordsPerSecond = 2.4;

        public Control? Create(ImportItem item)
        {
            if (item is not PassageItem passage) return null;
            var words = passage.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            return PanelParts.CreatePanel($"Passage {passage.Number}",
                PanelParts.CreateText(passage.Text),
                PanelParts.CreateText($"{words} words, about {Math.Max(1, Math.Round(words / WordsPerSecond))} seconds", isDim: true));
        }
    }

    internal class VideoPanel(MainViewModel vm) : IItemPanel
    {
        public Control? Create(ImportItem item)
        {
            if (item is not FileItem { Kind: FileKind.Video } video) return null;
            return PanelParts.CreatePanel(Path.GetFileName(video.Path),
                PanelParts.CreateText("Video, " + PanelParts.GetSize(video.Path), isDim: true),
                PanelParts.CreateButton("Add to the videos", "Opens it in the area Videos", () =>
                {
                    vm.Videos.Add([video.Path]);
                    vm.Open(Area.Videos);
                }));
        }
    }

    internal class AudioPanel : IItemPanel
    {
        public Control? Create(ImportItem item) => item is not FileItem { Kind: FileKind.Audio } audio ? null
            : PanelParts.CreatePanel(Path.GetFileName(audio.Path), PanelParts.CreateText("Sound, " + PanelParts.GetSize(audio.Path), isDim: true));
    }

    internal class MissingPanel : IItemPanel
    {
        public Control? Create(ImportItem item) => item is not MissingItem missing ? null
            : PanelParts.CreatePanel("Missing file", PanelParts.CreateText(missing.Link),
                PanelParts.CreateText(missing.Link.Contains("://")
                    ? "Files from the internet are not downloaded."
                    : "It is not in the opened folder, or its format can not be used.", isDim: true));
    }
}
