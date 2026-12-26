using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Views.Explorer;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components;
using System.Linq;

namespace Skmr.Editor.Material.App.Views
{
    /// <summary>Picture, name and format of the opened file, above its details</summary>
    internal class SelectionHeader : StackPanel
    {
        public SelectionHeader(MainViewModel vm)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            var icon = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var name = Palette.CreateTitle("");
            name.Margin = new(0, 8, 0, 0);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var format = Parts.CreateHint();
            var open = Parts.CreateMainButton("Open in Review", "Watch it and write something down (Enter)", () =>
            {
                if (vm.Files.Opened is { } file) vm.Review(file);
            });
            Spacing = 6;
            Margin = new(12, 4, 12, 0);
            Children.AddRange([new Panel { Height = 160, Background = Palette.Track, Children = { icon, image } }, name, format, open]);

            void Update()
            {
                if (vm.Files.Opened is not { } file) return;
                var summary = vm.Summaries.Get(file);
                image.Source = summary.Picture;
                icon.Child = summary.Picture is null ? Parts.CreateIcon(ExplorerCategories.Get(file.Kind).Icon, 48) : null;
                name.Text = file.Name;
                ToolTip.SetTip(name, file.Path);
                format.Text = summary.Error ?? summary.Format;
                format.Foreground = summary.Error is null ? Palette.DimText : Palette.Error;
            }
            vm.Files.OpenedChanged += Update;
            vm.Summaries.Changed += path =>
            {
                if (path == vm.Files.Opened?.Path) Update();
            };
            Update();
        }
    }

    /// <summary>The most important things about the opened file: what the user wrote down, and what was measured</summary>
    internal class SelectionPanel : UserControl
    {
        public SelectionPanel(MainViewModel vm)
        {
            var error = new TextBlock { FontSize = 11, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, Margin = new(12, 4, 8, 4) };
            var notes = MetadataPanel.CreateSection("Notes", new NoteList(vm.Notes));
            var values = new StackPanel { Margin = new(12, 0, 8, 0), Spacing = 6 };
            var measured = MetadataPanel.CreateSection("Measured", values);
            var content = new StackPanel { Margin = new(0, 0, 0, 12), Children = { new SelectionHeader(vm), MetadataPanel.CreateSection("Tags", error, new TagEditor(vm.Notes)), notes, measured } };
            Background = Palette.Background;
            Content = CreateContent(vm, content);

            QueueState? shown = null;
            void Update()
            {
                shown = vm.Files.Opened is { } opened ? vm.Queue.Find(opened.Path)?.State : null;
                error.Text = vm.Notes.Error;
                error.IsVisible = error.Text is not null;
                notes.IsVisible = vm.Notes.Opened.Times.Count > 0;
                measured.IsVisible = vm.Files.Opened?.Kind == FileKind.Video;
                if (!measured.IsVisible) return;

                var file = vm.Files.Opened!;
                values.Children.Clear();
                var summary = vm.Summaries.Get(file);
                if (summary.Analysis is { } analysis)
                {
                    foreach (var (info, description) in analysis.Data)
                    {
                        var value = Parts.CreateText(description);
                        value.TextWrapping = TextWrapping.Wrap;
                        // The opened file is also the selected video
                        var title = Parts.CreateText(vm.Videos.Selected is { } video && video.Path == file.Path && video.GetSoundName(info) is { } sound ? $"{info.Measurement}, {sound}" : info.Name, Palette.DimText, 11);
                        title.TextWrapping = TextWrapping.Wrap;
                        values.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("100,*"), Children = { title.Col(0), value.Col(1) } });
                    }
                    return;
                }
                var item = vm.Queue.Find(file.Path);
                values.Children.Add(Parts.CreateHint(item?.IsActive == true ? "The analysis is not finished yet"
                    : !vm.Library.IsAnalyzed(file) ? "Not analyzed yet" : summary.IsLoaded ? "The saved analysis can not be read" : "Loading…"));
                if (item?.IsActive == true || vm.Library.IsAnalyzed(file) && !summary.IsLoaded) return;
                var analyze = Palette.CreateButton("Analyze", "With the profile of its folder", () => vm.Queue.Analyze([file]));
                analyze.Background = Palette.Item;
                analyze.HorizontalAlignment = HorizontalAlignment.Left;
                values.Children.Add(analyze);
            }
            void UpdateIf(string path)
            {
                if (path == vm.Files.Opened?.Path) Update();
            }
            vm.Notes.OpenedChanged += Update;
            vm.Files.OpenedChanged += Update;
            vm.Library.AnalyzedChanged += Update;
            vm.Summaries.Changed += UpdateIf;
            vm.Videos.VideoChanged += x =>
            {
                // The names of its sounds are known. Not for every step of the progress
                if (x.State == AnalysisState.None) UpdateIf(x.Path);
            };
            vm.Queue.Changed += Update;
            vm.Queue.ItemChanged += x =>
            {
                // Not for every step of the progress
                if (x.State != shown) UpdateIf(x.File.Path);
            };
            Update();
        }

        /// <summary>Can be scrolled, and explains what to do as long as no file is opened</summary>
        public static Panel CreateContent(MainViewModel vm, Control content)
        {
            var hint = new TextBlock { Text = "Choose a file to see more about it", FontSize = 12, Foreground = Palette.DimText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            void Update()
            {
                content.IsVisible = vm.Files.Opened is not null;
                hint.IsVisible = !content.IsVisible;
            }
            vm.Files.OpenedChanged += Update;
            Update();
            return new Panel { Background = Palette.Background, Children = { new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content }, hint } };
        }
    }
}
