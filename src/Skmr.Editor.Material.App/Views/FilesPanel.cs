using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Docking;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.App.Views
{
    /// <summary>The files of the chosen folder as large pictures. Only the visible ones exist, so that a folder can have thousands of them.</summary>
    internal class FilesPanel : UserControl
    {
        private const double MinimumWidth = 230, Gap = 12;

        private readonly MainViewModel vm;
        private readonly Canvas canvas = new() { VerticalAlignment = VerticalAlignment.Top };
        private readonly ScrollViewer scroll;

        // By their place in the list
        private readonly Dictionary<int, FileTile> tiles = [];
        private readonly Stack<FileTile> unused = [];
        private int columns = 1;
        private double tileWidth, rowHeight;

        public FilesPanel(MainViewModel vm)
        {
            this.vm = vm;
            var library = vm.Library;
            var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var updates = new List<Action>();
            foreach (var (name, kind) in new (string, FileKind?)[] { ("All", null), ("Videos", FileKind.Video), ("Audio", FileKind.Audio), ("Pictures", FileKind.Picture) })
            {
                var button = Palette.CreateButton(name, null, () => library.SetKind(kind));
                kinds.Children.Add(button);
                updates.Add(() => Palette.SetAccent(button, library.Kind == kind));
            }
            var order = Parts.CreateBox();
            order.ItemsSource = new[] { "Newest first", "Oldest first", "Name" };
            order.SelectedIndex = (int)library.Order;
            order.SelectionChanged += (_, _) => library.SetOrder((FileOrder)order.SelectedIndex);
            ToolTip.SetTip(order, "The date is the one of the file, normally the end of the recording");
            var count = Parts.CreateText(color: Palette.DimText, size: 11);
            var hint = new TextBlock { FontSize = 12, Foreground = Palette.DimText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = canvas };

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
                        ColumnSpacing = 8,
                        Margin = new(12, 6, 12, 8),
                        Children = { kinds.Col(0), count.Col(1), Parts.CreateText("Sorted by", Palette.DimText, 11).Col(2), order.Col(3) },
                    }.Row(0),
                    new Panel { Children = { scroll, hint } }.Row(1),
                },
            };

            void UpdateFilters()
            {
                foreach (var update in updates) update();
                count.Text = library.Shown.Count == 1 ? "1 file" : $"{library.Shown.Count} files";
                hint.Text = library.Shown.Count > 0 ? null : library.IsFiltering && library.GetFiles(library.Folder).Any() ? "Nothing was found"
                    : library.IsLoading ? "Reading the folders…" : library.Folders.Count == 0 ? "Add a folder to see its files" : "There are no videos, sounds or pictures in this folder";
            }
            library.ShownChanged += () =>
            {
                UpdateFilters();
                Arrange();
            };
            library.FoldersChanged += UpdateFilters;
            library.FolderChanged += () => scroll.Offset = default;
            vm.Files.OpenedChanged += UpdateTiles;
            vm.Notes.Changed += UpdateTiles;
            vm.Queue.Changed += UpdateTiles;
            vm.Queue.ItemChanged += x => UpdateTile(x.File.Path);
            vm.Summaries.Changed += UpdateTile;
            scroll.ScrollChanged += (_, _) => Arrange();
            scroll.SizeChanged += (_, _) => Arrange();
            UpdateFilters();
        }

        private void UpdateTiles()
        {
            foreach (var tile in tiles.Values) tile.Update();
        }

        private void UpdateTile(string path) => tiles.Values.FirstOrDefault(x => x.File?.Path == path)?.Update();

        /// <summary>Creates and places the tiles that are visible.</summary>
        private void Arrange()
        {
            var files = vm.Library.Shown;
            var width = scroll.Viewport.Width - Gap;
            var height = scroll.Viewport.Height;
            if (width <= MinimumWidth / 2 || height <= 0) return;

            columns = Math.Max(1, (int)(width / (MinimumWidth + Gap)));
            tileWidth = Math.Floor(width / columns - Gap);
            var tileHeight = Math.Round(tileWidth * 9 / 16) + FileTile.StripHeight + FileTile.TextHeight;
            rowHeight = tileHeight + Gap;
            canvas.Height = (files.Count + columns - 1) / columns * rowHeight;

            var first = Math.Max(0, (int)(scroll.Offset.Y / rowHeight)) * columns;
            var end = Math.Min(files.Count, ((int)((scroll.Offset.Y + height) / rowHeight) + 1) * columns);
            // A tile that still shows the same file does not have to be drawn again
            var old = tiles.Values.Where(x => x.File is not null).ToDictionary(x => x.File!.Path);
            var remaining = tiles.Values.ToHashSet();
            tiles.Clear();
            var missing = new List<int>();
            for (int i = first; i < end; i++)
            {
                if (old.Remove(files[i].Path, out var tile))
                {
                    tiles.Add(i, tile);
                    remaining.Remove(tile);
                }
                else missing.Add(i);
            }
            foreach (var tile in remaining) unused.Push(tile);
            foreach (var i in missing)
            {
                if (!unused.TryPop(out var tile)) canvas.Children.Add(tile = new FileTile(vm));
                tiles.Add(i, tile);
            }
            foreach (var (i, tile) in tiles)
            {
                (tile.Width, tile.Height, tile.IsVisible) = (tileWidth, tileHeight, true);
                Canvas.SetLeft(tile, Gap + i % columns * (tileWidth + Gap));
                Canvas.SetTop(tile, i / columns * rowHeight);
                tile.Show(files[i]);
                tile.Update();
            }
            foreach (var tile in unused) tile.IsVisible = false;
        }

        /// <returns>What a key does while the panel is used, null for nothing</returns>
        public Action? GetCommand(Key key)
        {
            var files = vm.Library.Shown;
            if (files.Count == 0) return null;
            var index = files.ToList().FindIndex(x => x.Path == vm.Files.Opened?.Path);
            return key switch
            {
                Key.Enter when index >= 0 => () => vm.Review(files[index]),
                Key.Left => () => Select(index - 1),
                Key.Right => () => Select(index + 1),
                Key.Up => () => Select(index - columns),
                Key.Down => () => Select(index + columns),
                Key.Home => () => Select(0),
                Key.End => () => Select(files.Count - 1),
                Key.PageUp => () => Select(index - columns * Math.Max(1, (int)(scroll.Viewport.Height / rowHeight))),
                Key.PageDown => () => Select(index + columns * Math.Max(1, (int)(scroll.Viewport.Height / rowHeight))),
                _ => null,
            };

            void Select(int target)
            {
                target = index < 0 ? 0 : Math.Clamp(target, 0, files.Count - 1);
                if (target != index) vm.Files.Open(files[target]);
                if (rowHeight <= 0) return;
                var top = target / columns * rowHeight;
                scroll.Offset = new Vector(0, Math.Clamp(scroll.Offset.Y, Math.Clamp(top + rowHeight - scroll.Viewport.Height, 0, top), top));
            }
        }
    }
}
