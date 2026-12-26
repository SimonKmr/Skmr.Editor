using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.Analyzer;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.App.Views
{
    /// <summary>What is measured in the chosen folder, and the button that begins it</summary>
    internal class AnalysisFolderPanel : UserControl
    {
        private readonly MainViewModel vm;
        private readonly StackPanel others = new() { Spacing = 2 };
        private int loads;

        public AnalysisFolderPanel(MainViewModel vm)
        {
            this.vm = vm;
            var library = vm.Library;
            var counts = Parts.CreateHint();
            var profileHint = Parts.CreateHint();
            var measured = new StackPanel { Spacing = 6 };
            var change = Palette.CreateButton("Change in Analyzers…", "Shows what the analyzers do, and switches them on and off", () => vm.Open(Area.Analyzers));
            change.Background = Palette.Item;
            change.HorizontalAlignment = HorizontalAlignment.Stretch;
            var analyze = Parts.CreateMainButton("", "The videos that were not analyzed yet, one after the other", () => vm.Queue.Analyze(vm.Queue.GetMissing(library.Folder)));
            var profile = new StackPanel { Spacing = 6, Children = { CreateTitle("Profile"), Parts.CreateProfileBox(vm.Profiles), profileHint, CreateTitle("It measures"), measured, change } };
            var othersTitle = CreateTitle("Folders with videos");

            Background = Palette.Background;
            Content = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new StackPanel
                {
                    Spacing = 6,
                    Margin = new(12, 6, 12, 12),
                    Children = { Parts.CreateFolderBox(library), counts, analyze, profile, othersTitle, others },
                },
            };

            void Update()
            {
                var videos = library.GetFiles(library.Folder).Where(x => x.Kind == FileKind.Video).ToArray();
                counts.Text = $"{GetCount(videos.Length)}, {videos.Count(x => !library.IsAnalyzed(x))} not analyzed";
                var missing = vm.Queue.GetMissing(library.Folder).Count;
                analyze.Content = missing == 0 ? "Nothing to analyze" : $"Analyze {GetCount(missing)}";
                analyze.IsEnabled = missing > 0;
                // Every folder has its own one
                profile.IsVisible = library.Folder is not null;
                othersTitle.IsVisible = library.Folders.Count > 0;
            }
            void UpdateProfile()
            {
                var profiles = vm.Profiles;
                profileHint.Text = profiles.Error ?? (profiles.Source is { } source && source != profiles.Folder
                    ? $"Comes from the folder {Path.GetFileName(source)}. Choosing another one only changes this folder." : "New files in this folder use it as well.");
                profileHint.Foreground = profiles.Error is null ? Palette.DimText : Palette.Error;
                measured.Children.Clear();
                foreach (var analyzer in profiles.Opened?.GetAnalyzers() ?? []) measured.Children.Add(CreateRow(analyzer));
                _ = UpdateOthers();
            }
            library.FoldersChanged += Update;
            library.FolderChanged += Update;
            library.AnalyzedChanged += Update;
            library.FoldersChanged += () => _ = UpdateOthers();
            vm.Queue.Changed += Update;
            var updateLater = Parts.Collect(Update);
            vm.Queue.ItemChanged += x =>
            {
                if (!x.IsActive) updateLater();
            };
            vm.Profiles.OpenedChanged += UpdateProfile;
            Update();
            UpdateProfile();
        }

        private static string GetCount(int videos) => videos == 1 ? "1 video" : $"{videos} videos";

        private static TextBlock CreateTitle(string text)
        {
            var title = Palette.CreateTitle(text);
            title.Margin = new(0, 12, 0, 0);
            return title;
        }

        /// <summary>Blue for the picture, orange for the sound</summary>
        public static Border CreateMark(AnalyzerInfo analyzer)
            => new() { Width = 10, Height = 10, CornerRadius = new(2), VerticalAlignment = VerticalAlignment.Center, Background = analyzer is SoundMeasurementInfo ? Palette.SoundAccent : Palette.Accent };

        private static Grid CreateRow(AnalyzerInfo analyzer) => new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            Children = { CreateMark(analyzer).Col(0), Parts.CreateText(analyzer.Name).Col(1), Parts.CreateText(analyzer is SoundMeasurementInfo ? "sound" : "picture", Palette.DimText, 11).Col(2) },
        };

        // The profiles are read from the folders
        private async Task UpdateOthers()
        {
            var load = ++loads;
            var used = vm.Library.GetFiles(null).Where(x => x.Kind == FileKind.Video).Select(x => Path.GetDirectoryName(x.Path)).ToHashSet();
            var folders = vm.Library.Folders.Where(x => used.Contains(x.Path)).ToArray();
            var names = await Task.Run(() => folders.Select(x => GetProfileName(x.Path)).ToArray());
            if (load != loads) return;

            others.Children.Clear();
            foreach (var (folder, name) in folders.Zip(names))
            {
                var row = new Border
                {
                    Padding = new(6, 3),
                    CornerRadius = new(2),
                    Background = folder.Path == vm.Library.Folder?.Path ? Palette.Selected : Brushes.Transparent,
                    Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { Parts.CreateText(folder.Name).Col(0), Parts.CreateText(name ?? "damaged", name is null ? Palette.Error : Palette.DimText, 11).Col(1) } },
                };
                ToolTip.SetTip(row, folder.Path);
                row.PointerPressed += (_, _) => vm.Library.Choose(folder);
                others.Children.Add(row);
            }
        }

        private string? GetProfileName(string folder)
        {
            try
            {
                return vm.Profiles.GetForFolder(folder).Name;
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>The videos that are analyzed, with a column for every analyzer</summary>
    internal class QueuePanel : UserControl
    {
        private static readonly AnalyzerInfo[] analyzers = [.. Analyzers.All.Where(x => x.IsAvailable)];
        private static string Columns => $"3*,2*,60,{string.Join("", analyzers.Select(_ => "110,"))}3*";

        // Only the visible ones exist, a library can have thousands of videos
        private readonly Dictionary<QueueItem, QueueRow> rows = [];

        public QueuePanel(MainViewModel vm)
        {
            var state = Parts.CreateText(color: Palette.DimText, size: 11);
            var clear = Palette.CreateButton("Clear", "Removes the finished ones from this list, their analysis stays", vm.Queue.Clear);
            var cancel = Palette.CreateButton("Cancel", "The finished videos keep their analysis", vm.Queue.CancelAll);
            clear.Background = cancel.Background = Palette.Item;
            var progress = new ProgressBar { Minimum = 0, Maximum = 1, MinWidth = 0, MinHeight = 0, Height = 4 };
            var list = new ItemsControl
            {
                ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
                ItemTemplate = new FuncDataTemplate<QueueItem>((item, _) => item is null ? null : CreateRow(vm, item)),
            };
            var hint = new TextBlock { Text = "Videos that are analyzed appear here. Choose a folder and press Analyze", FontSize = 12, Foreground = Palette.DimText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), ColumnSpacing = 8, Margin = new(12, 10, 12, 6) };
            string[] names = ["File", "Folder", "Length", .. analyzers.Select(x => x.Name), "Result"];
            for (int i = 0; i < names.Length; i++)
            {
                var name = Parts.CreateText(names[i], Palette.DimText, 11);
                ToolTip.SetTip(name, names[i]);
                header.Children.Add(name.Col(i));
            }

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,Auto,Auto,1,*"),
                Children =
                {
                    new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8, Margin = new(12, 4, 12, 8), MinHeight = 24, Children = { state.Col(0), clear.Col(1), cancel.Col(2) } }.Row(0),
                    new Border { Margin = new(12, 0), Child = progress }.Row(1),
                    header.Row(2),
                    new Border { Background = Palette.Border, Margin = new(12, 0) }.Row(3),
                    new Panel { Children = { new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list }, hint } }.Row(4),
                },
            };

            void Update()
            {
                var items = vm.Queue.Items;
                var completed = items.Count(x => !x.IsActive);
                state.Text = items.Count == 0 ? null : $"{completed} of {items.Count} done";
                progress.Value = items.Count == 0 ? 0 : items.Sum(x => x.IsActive ? x.Progress : 1) / items.Count;
                hint.IsVisible = items.Count == 0;
                clear.IsVisible = completed > 0;
                cancel.IsVisible = vm.Queue.IsActive;
            }
            vm.Queue.Changed += () =>
            {
                list.ItemsSource = vm.Queue.Items.ToArray();
                Update();
            };
            var updateLater = Parts.Collect(Update);
            vm.Queue.ItemChanged += item =>
            {
                if (rows.TryGetValue(item, out var row)) row.Update();
                updateLater();
            };
            vm.Summaries.Changed += path =>
            {
                if (vm.Queue.Find(path) is { } item && rows.TryGetValue(item, out var row)) row.Update();
            };
            Update();
        }

        private QueueRow CreateRow(MainViewModel vm, QueueItem item)
        {
            var row = new QueueRow(vm, item);
            row.AttachedToVisualTree += (_, _) =>
            {
                rows[item] = row;
                row.Update();
            };
            row.DetachedFromVisualTree += (_, _) =>
            {
                // Maybe there is already another one
                if (rows.GetValueOrDefault(item) == row) rows.Remove(item);
            };
            return row;
        }

        private class QueueRow : Border
        {
            private readonly MainViewModel vm;
            private readonly QueueItem item;
            private readonly Image image = new() { Stretch = Stretch.UniformToFill };
            private readonly TextBlock length = Parts.CreateText(color: Palette.DimText, size: 11);
            private readonly TextBlock result = Parts.CreateText(size: 11);
            private readonly List<(AnalyzerInfo Analyzer, TextBlock Text, ProgressBar Bar)> cells = [];

            public QueueRow(MainViewModel vm, QueueItem item)
            {
                (this.vm, this.item) = (vm, item);
                var folder = Path.GetDirectoryName(item.File.Path) ?? "";
                var name = Parts.CreateText(item.File.Name);
                var grid = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions(Columns),
                    ColumnSpacing = 8,
                    Children =
                    {
                        new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10, Children = { new Border { Width = 68, Height = 38, Background = Palette.Track, ClipToBounds = true, Child = image }.Col(0), name.Col(1) } }.Col(0),
                        Parts.CreateText(Path.GetFileName(folder) is { Length: > 0 } folderName ? folderName : folder, Palette.DimText).Col(1),
                        length.Col(2),
                        result.Col(3 + analyzers.Length),
                    },
                };
                for (int i = 0; i < analyzers.Length; i++)
                {
                    var text = Parts.CreateText(color: Palette.DimText, size: 11);
                    var bar = new ProgressBar { Minimum = 0, Maximum = 1, MinWidth = 0, MinHeight = 0, Height = 6, CornerRadius = new(3), VerticalAlignment = VerticalAlignment.Center };
                    cells.Add((analyzers[i], text, bar));
                    grid.Children.Add(new Panel { Children = { text, bar } }.Col(3 + i));
                }
                Padding = new(12, 5);
                Background = Brushes.Transparent;
                Child = grid;
                ToolTip.SetTip(this, item.File.Path);
                PointerPressed += (_, e) =>
                {
                    if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                    if (e.ClickCount == 2) vm.Review(item.File);
                    else if (vm.Files.Opened?.Path != item.File.Path) vm.Files.Open(item.File);
                };
                var menu = new ContextMenu();
                menu.Opening += (_, _) =>
                {
                    menu.Items.Clear();
                    foreach (var (command, isEnabled, run) in Parts.GetCommands(vm, item.File)) menu.Items.Add(Palette.CreateMenuItem(command, isEnabled, run));
                };
                ContextMenu = menu;
                Update();
            }

            public void Update()
            {
                var summary = vm.Summaries.Get(item.File);
                image.Source = summary.Picture;
                length.Text = summary.Duration is TimeSpan duration ? VideoTexts.GetDuration(duration) : null;
                Background = item.State == QueueState.Running ? Palette.Item : Brushes.Transparent;
                foreach (var (analyzer, text, bar) in cells)
                {
                    var isUsed = item.Analyzers?.Contains(analyzer) != false;
                    bar.IsVisible = item.State == QueueState.Running && isUsed;
                    bar.Value = item.Progress;
                    text.IsVisible = !bar.IsVisible;
                    var isDone = item.State == QueueState.Finished && analyzer.Data.All(item.Data.Contains) && isUsed;
                    text.Text = isDone ? "✓" : !isUsed ? "not used" : "–";
                    text.FontSize = isDone ? 14 : 11;
                    text.Foreground = isDone ? Palette.GraphicAccent : Palette.DimText;
                }
                result.Text = item.State switch
                {
                    QueueState.Waiting => "waiting",
                    QueueState.Running => "analyzing",
                    QueueState.Canceled => "canceled",
                    QueueState.Failed => item.Error,
                    _ => summary.Analysis is { } analysis ? string.Join(", ", analysis.Data.Where(x => x.Info.Kind == DataKind.Feature).Select(x => $"{x.Info.Name}: {x.Description}").DefaultIfEmpty("finished")) : "finished",
                };
                result.Foreground = item.State == QueueState.Failed ? Palette.Error : item.State == QueueState.Running ? Palette.Text : Palette.DimText;
                ToolTip.SetTip(result, result.Text);
            }
        }
    }
}
