using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Skmr.Editor.MotionGraphics.UI.Import;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Import
{
    /// <summary>The files of the opened folder</summary>
    internal class FileTree : UserControl
    {
        /// <param name="File">null for a folder</param>
        private record Node(string Name, SourceFile? File, List<Node> Children);

        private readonly ImportViewModel vm;

        public FileTree(ImportViewModel vm)
        {
            this.vm = vm;
            var open = Palette.CreateButton("Open folder…", "A folder with your scripts and pictures", SelectFolder);
            var reload = Palette.CreateButton("↻", "Read the folder again", () =>
            {
                if (vm.Folder is SourceFolder folder) _ = vm.OpenFolder(folder.Path);
            });
            open.Background = reload.Background = Palette.Item;
            var path = new TextBlock { FontSize = 11, Foreground = Palette.DimText, Margin = new(8, 0, 8, 6), TextTrimming = TextTrimming.PrefixCharacterEllipsis };
            var hint = new TextBlock { FontSize = 12, Foreground = Palette.DimText, Margin = new(8, 12), TextWrapping = TextWrapping.Wrap };
            var tree = new TreeView
            {
                Background = Palette.Background,
                ItemTemplate = new FuncTreeDataTemplate<Node>((node, _) => new TextBlock
                {
                    Text = node?.Name,
                    FontSize = 12,
                    Foreground = node?.File is null or { Kind: FileKind.Script } ? Palette.Text : Palette.DimText,
                }, node => node.Children),
            };
            // Also when it is clicked again
            tree.Tapped += (_, _) =>
            {
                if (tree.SelectedItem is Node { File: SourceFile file }) _ = vm.Open(file);
            };

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,Auto,*"),
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                        Margin = new(0, 6, 8, 6),
                        Children = { Palette.CreateTitle("Files").Col(0), reload.Col(1), open.Col(2) },
                    }.Row(0),
                    path.Row(1),
                    new Panel { Children = { tree, hint } }.Row(2),
                },
            };
            open.Margin = new(4, 0, 0, 0);

            string? shown = null;
            void Update()
            {
                var folder = vm.Folder;
                reload.IsVisible = folder is not null;
                path.Text = folder?.Path;
                var nodes = folder is null ? [] : CreateNodes(folder.Files);
                tree.ItemsSource = nodes;
                shown = folder?.Path;
                hint.Text = folder is null ? "Open the folder in which you write your scripts, for example your vault of Obsidian." : "There are no scripts, pictures, videos or sounds in this folder.";
                hint.IsVisible = nodes.Count == 0;
            }
            vm.FolderChanged += Update;
            Update();
        }

        private static List<Node> CreateNodes(IEnumerable<SourceFile> files)
        {
            var root = new Node("", null, []);
            var folders = new Dictionary<string, Node> { [""] = root };
            Node GetFolder(string path)
            {
                if (folders.TryGetValue(path, out var node)) return node;
                var end = path.LastIndexOf('/');
                node = new Node(path[(end + 1)..], null, []);
                folders.Add(path, node);
                GetFolder(end < 0 ? "" : path[..end]).Children.Add(node);
                return node;
            }

            foreach (var file in files) GetFolder(file.Folder).Children.Add(new Node(file.Name, file, []));
            foreach (var folder in folders.Values)
            {
                var sorted = folder.Children.OrderBy(x => x.File is not null).ThenBy(x => x.File?.Kind).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                folder.Children.Clear();
                folder.Children.AddRange(sorted);
            }
            return root.Children;
        }

        private async void SelectFolder()
        {
            var folders = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open folder" });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is string path) await vm.OpenFolder(path);
        }
    }
}
