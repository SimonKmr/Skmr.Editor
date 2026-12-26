using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.App.Views
{
    /// <summary>The folders of the library, and the filters for the files in them</summary>
    internal class FoldersPanel : UserControl
    {
        // More would take the space of the folders, the search finds the others
        private const int MaximumTags = 30;

        private readonly LibraryViewModel vm;
        private readonly StackPanel folders = new();
        private readonly HashSet<string> closed = [];
        private readonly Action updateRows;

        public FoldersPanel(LibraryViewModel vm)
        {
            this.vm = vm;
            var add = Palette.CreateButton("Add folder…", "The files stay where they are. You can also drop a folder on the window (Ctrl+O)", () => AddFolder(vm, this));
            add.Background = Palette.Item;
            add.HorizontalAlignment = HorizontalAlignment.Right;
            add.Margin = new(8, 4);
            var search = new TextBox { Watermark = "Search files, tags and notes", FontSize = 11, MinHeight = 0, Height = 24, Padding = new(6, 2), Margin = new(8, 2, 8, 6), VerticalContentAlignment = VerticalAlignment.Center };
            search.TextChanged += (_, _) =>
            {
                if ((search.Text ?? "").Trim() != vm.Search) vm.SetSearch(search.Text ?? "");
            };
            search.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Escape or Key.Enter)) return;
                if (e.Key == Key.Escape) search.Text = "";
                TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
                e.Handled = true;
            };
            var error = new TextBlock { FontSize = 11, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, Margin = new(12, 4, 8, 4) };
            var tags = new WrapPanel { Margin = new(12, 0, 8, 0) };
            var tagTitle = CreateTitle("Tags");
            var states = new StackPanel { Margin = new(12, 0, 8, 12) };
            var updates = new List<Action>();
            void AddState(string name, Func<bool> isOn, Func<int> getCount, Action<bool> set)
            {
                var check = new CheckBox { Content = name, FontSize = 12, MinWidth = 0, MinHeight = 0, Height = 24, Focusable = false };
                var count = Parts.CreateText(color: Palette.DimText, size: 11);
                check.IsCheckedChanged += (_, _) =>
                {
                    if (check.IsChecked != isOn()) set(check.IsChecked == true);
                };
                states.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { check.Col(0), count.Col(1) } });
                updates.Add(() =>
                {
                    check.IsChecked = isOn();
                    count.Text = $"{getCount()}";
                });
            }
            AddState("Not analyzed", () => vm.ShowsNotAnalyzed, () => vm.Counts.NotAnalyzed, vm.SetNotAnalyzed);
            AddState("Analyzed", () => vm.ShowsAnalyzed, () => vm.Counts.Analyzed, vm.SetAnalyzed);
            AddState("With notes", () => vm.ShowsWithNotes, () => vm.Counts.WithNotes, vm.SetWithNotes);

            var filters = new StackPanel { Children = { tagTitle, tags, CreateTitle("State"), states } };
            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"),
                Children =
                {
                    add.Row(0),
                    search.Row(1),
                    error.Row(2),
                    new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = new StackPanel { Children = { folders, filters } } }.Row(3),
                },
            };

            void UpdateFolders()
            {
                error.Text = vm.Error;
                error.IsVisible = vm.Error is not null;
                filters.IsVisible = vm.Folders.Count > 0;
                folders.Children.Clear();
                if (vm.Folders.Count == 0)
                {
                    var hint = Parts.CreateHint(vm.IsLoading ? "Reading the folders…" : "Add the folder with your recordings. Its files are listed here, they are neither moved nor changed.");
                    hint.Margin = new(12, 8);
                    folders.Children.Add(hint);
                    return;
                }
                folders.Children.Add(CreateRow(null, false));
                // The ones in a closed folder are not shown
                int? hiddenDepth = null;
                for (int i = 0; i < vm.Folders.Count; i++)
                {
                    var folder = vm.Folders[i];
                    if (folder.Depth > hiddenDepth) continue;
                    hiddenDepth = closed.Contains(folder.Path) ? folder.Depth : null;
                    folders.Children.Add(CreateRow(folder, i + 1 < vm.Folders.Count && vm.Folders[i + 1].Depth > folder.Depth));
                }
            }
            void UpdateFilters()
            {
                foreach (var update in updates) update();
                tags.Children.Clear();
                foreach (var tag in vm.Tags.OrderByDescending(vm.IsChosen).Take(MaximumTags))
                {
                    var button = Palette.CreateChip(tag, null, () => vm.ToggleTag(tag));
                    if (vm.IsChosen(tag)) Palette.SetAccent(button);
                    tags.Children.Add(button);
                }
                tagTitle.IsVisible = tags.IsVisible = tags.Children.Count > 0;
            }
            updateRows = UpdateFolders;
            vm.FoldersChanged += UpdateFolders;
            vm.FolderChanged += UpdateFolders;
            vm.ShownChanged += UpdateFilters;
            UpdateFolders();
            UpdateFilters();
        }

        private static TextBlock CreateTitle(string text)
        {
            var title = Palette.CreateTitle(text);
            title.Margin = new(12, 14, 8, 6);
            return title;
        }

        /// <param name="folder">null for all files</param>
        private Border CreateRow(LibraryFolder? folder, bool hasChildren)
        {
            var isSelected = folder?.Path == vm.Folder?.Path;
            var name = Parts.CreateText(folder?.Name ?? "All files", folder?.Error is null ? Palette.Text : Palette.Error);
            var arrow = Parts.CreateText(!hasChildren ? "" : closed.Contains(folder!.Path) ? "▸" : "▾", Palette.DimText);
            var arrowArea = new Border { Width = 18, Background = Brushes.Transparent, Child = arrow };
            var count = Parts.CreateText(folder?.Error is null ? $"{folder?.Count ?? vm.Count}" : "", Palette.DimText, 11);
            var row = new Border
            {
                Height = 26,
                Padding = new(8 + 14 * (folder?.Depth ?? 0), 0, 12, 0),
                Background = isSelected ? Palette.Selected : Brushes.Transparent,
                Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { arrowArea.Col(0), name.Col(1), count.Col(2) } },
            };
            ToolTip.SetTip(row, folder is null ? null : folder.Error is null ? folder.Path : $"{folder.Path}\n{folder.Error}");
            if (hasChildren)
            {
                arrowArea.PointerPressed += (_, e) =>
                {
                    if (!e.GetCurrentPoint(arrowArea).Properties.IsLeftButtonPressed) return;
                    if (!closed.Remove(folder!.Path)) closed.Add(folder.Path);
                    e.Handled = true;
                    Dispatcher.UIThread.Post(updateRows);
                };
            }
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) vm.Choose(folder);
            };
            if (folder is { IsRoot: true })
            {
                row.ContextMenu = new ContextMenu
                {
                    Items = { Palette.CreateMenuItem("Remove from library", true, () => _ = vm.RemoveFolder(folder)) },
                };
            }
            return row;
        }

        public static async void AddFolder(LibraryViewModel vm, Control owner)
        {
            var chosen = await TopLevel.GetTopLevel(owner)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add folder", AllowMultiple = true });
            foreach (var folder in chosen)
            {
                if (folder.TryGetLocalPath() is string path) await vm.AddFolder(path);
            }
        }
    }
}
