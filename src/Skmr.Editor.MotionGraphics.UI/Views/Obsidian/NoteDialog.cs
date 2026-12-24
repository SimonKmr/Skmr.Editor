using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Skmr.Editor.MotionGraphics.UI.Obsidian;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views.Obsidian
{
    /// <summary>Selects a note of a vault. The result is null when it was closed.</summary>
    internal class NoteDialog : Window
    {
        // For the next time, also when Obsidian does not know the folder
        private static string? lastVault;

        private readonly List<string> paths = [.. ObsidianVault.FindKnown()];
        private readonly ComboBox vaults = Palette.CreateComboBox();
        private readonly TextBox search = new() { Watermark = "Search", FontSize = 12, MinHeight = 0, Padding = new(6, 4), Margin = new(0, 8) };
        private readonly ListBox list = new() { Background = Palette.Track };
        private readonly TextBlock message = new() { FontSize = 12, Foreground = Palette.DimText, Margin = new(16), TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false };
        private readonly Button use = new() { Content = "Use as script", IsEnabled = false };
        private ObsidianVault? vault;

        public NoteDialog()
        {
            Title = "Script from Obsidian";
            Width = 560;
            Height = 620;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Palette.Background;

            var folder = Palette.CreateButton("Other folder…", "A vault that is not in the list", SelectFolder);
            folder.Background = Palette.Item;
            vaults.Width = 260;
            ToolTip.SetTip(vaults, "The vaults of Obsidian on this computer");
            vaults.SelectionChanged += (_, _) =>
            {
                if (vaults.SelectedIndex >= 0) Load(paths[vaults.SelectedIndex]);
            };

            list.ItemTemplate = new FuncDataTemplate<ObsidianFile>((note, _) => note is null ? null : CreateItem(note));
            list.SelectionChanged += (_, _) => use.IsEnabled = list.SelectedItem is not null;
            list.DoubleTapped += (_, e) =>
            {
                if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(true) is not null) Accept();
            };
            search.TextChanged += (_, _) => ShowNotes();
            use.Click += (_, _) => Accept();
            var cancel = new Button { Content = "Cancel" };
            cancel.Click += (_, _) => Close();
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

            Content = new Grid
            {
                Margin = new(16),
                RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"),
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }.With(vaults, folder).Row(0),
                    search.Row(1),
                    new Panel { Children = { list, message } }.Row(2),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) }.With(use, cancel).Row(3),
                },
            };

            message.Text = "Select the folder of your vault.";
            if (lastVault is not null && !paths.Contains(lastVault) && Directory.Exists(lastVault)) paths.Add(lastVault);
            UpdateVaults(Math.Max(0, lastVault is null ? 0 : paths.IndexOf(lastVault)));
            Opened += (_, _) => search.Focus();
        }

        private static Grid CreateItem(ObsidianFile note) => new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = note.Name, FontSize = 13, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = note.Folder, FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = note.Folder != "" },
                    },
                }.Col(0),
                new TextBlock { Text = note.Modified.ToString("yyyy-MM-dd"), FontSize = 11, Foreground = Palette.DimText, Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Col(1),
            },
        };

        private void UpdateVaults(int selected)
        {
            vaults.ItemsSource = paths.Select(x => Path.GetFileName(Path.TrimEndingDirectorySeparator(x))).ToArray();
            vaults.SelectedIndex = paths.Count == 0 ? -1 : selected;
        }

        private async void SelectFolder()
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select the vault" });
            if (folders.Count == 0 || folders[0].TryGetLocalPath() is not string path) return;
            if (!paths.Contains(path)) paths.Add(path);
            UpdateVaults(paths.IndexOf(path));
        }

        private async void Load(string path)
        {
            vault = null;
            lastVault = path;
            list.ItemsSource = null;
            message.Text = "Loading";
            message.IsVisible = true;
            try
            {
                var loaded = await Task.Run(() => new ObsidianVault(path));
                // Another one was selected in the meantime
                if (lastVault != path) return;
                vault = loaded;
                ShowNotes();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (lastVault == path) message.Text = e.Message;
            }
        }

        private void ShowNotes()
        {
            if (vault is null) return;
            var words = (search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var notes = vault.Notes.Where(x => words.All(word => $"{x.Folder}/{x.Name}".Contains(word, StringComparison.CurrentCultureIgnoreCase))).ToArray();
            list.ItemsSource = notes;
            list.SelectedIndex = notes.Length > 0 ? 0 : -1;
            message.Text = vault.Notes.Count == 0 ? "There are no notes in this folder." : "No note has this name.";
            message.IsVisible = notes.Length == 0;
        }

        private void Accept()
        {
            if (vault is not null && list.SelectedItem is ObsidianFile note) Close(new SelectedNote(vault, note));
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            // An open list of vaults uses the keys itself
            if (vaults.IsDropDownOpen || vaults.IsFocused) return;
            var step = e.Key switch { Key.Down => 1, Key.Up => -1, _ => 0 };
            if (step != 0 && list.ItemCount > 0)
            {
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + step, 0, list.ItemCount - 1);
                list.ScrollIntoView(list.SelectedIndex);
            }
            else if (e.Key == Key.Enter && e.Source is not Button) Accept();
            else if (e.Key == Key.Escape) Close();
            else return;
            e.Handled = true;
        }
    }

    internal record SelectedNote(ObsidianVault Vault, ObsidianFile Note);
}
