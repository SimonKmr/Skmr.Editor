using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Files
{
    /// <summary>The files of the project, and below them the ones of the opened folder</summary>
    internal class FileList : UserControl
    {
        /// <param name="file">null for a folder</param>
        private class Node(string name, SourceFile? file = null)
        {
            public string Name => name;
            public SourceFile? File => file;
            public ObservableCollection<Node> Children { get; } = [];
            public bool IsExpanded { get; set; }
        }

        // More rows would take too long to create. Folders with more files show the first ones, and with more results the folders stay closed.
        private const int MaximumFiles = 200;

        private readonly FilesViewModel vm;
        private readonly VideosViewModel videos;
        private readonly TreeView tree;
        private readonly SearchBar<FileKind> search = new((FileKind.Video, "Videos"), (FileKind.Audio, "Audio"), (FileKind.Picture, "Pictures"), (FileKind.Script, "Scripts"));
        private readonly Node project = new("Project") { IsExpanded = true };
        private readonly ObservableCollection<Node> roots = [];

        // Everything in the opened folder
        private Node? completeFolder;

        // What is shown of it without a search, and now
        private Node? unfilteredFolder;
        private Node? folder;
        private bool isUpdating;

        /// <summary>The selected row is the opened file. It is not if a folder is selected, or if the search hides the file.</summary>
        public bool IsOpenedSelected => tree.SelectedItem is Node { File: SourceFile file } && file.Path == vm.Opened?.Path;

        /// <summary>The keys belong to the folder in the list, for example to open it</summary>
        public bool IsFolderFocused => tree.SelectedItem is Node { File: null } && tree.IsKeyboardFocusWithin;

        public FileList(FilesViewModel vm, VideosViewModel videos)
        {
            this.vm = vm;
            this.videos = videos;
            var add = Palette.CreateButton("Add files…", "Videos, sounds, pictures and scripts. You can also drop them here from the file explorer", SelectFiles);
            var open = Palette.CreateButton("Open folder…", "Shows a folder without adding it, for example the one with your scripts", SelectFolder);
            add.Background = open.Background = Palette.Item;
            search.Margin = new(8, 0, 8, 4);
            var error = new TextBlock { FontSize = 12, Foreground = Palette.Error, Margin = new(8, 0, 8, 6), TextWrapping = TextWrapping.Wrap };
            var hint = new TextBlock
            {
                FontSize = 12,
                Foreground = Palette.DimText,
                Margin = new(8, 12),
                TextWrapping = TextWrapping.Wrap,
                IsHitTestVisible = false,
            };
            tree = new TreeView
            {
                Background = Palette.Background,
                ItemsSource = roots,
                Resources =
                {
                    ["TreeViewItemBackgroundSelected"] = Palette.Selected,
                    ["TreeViewItemBackgroundSelectedPointerOver"] = Palette.Selected,
                    ["TreeViewItemBackgroundSelectedPressed"] = Palette.Selected,
                },
                ItemTemplate = new FuncTreeDataTemplate<Node>((node, _) => node is null ? new Panel() : CreateRow(node), node => node.Children),
            };
            // Long names are shortened instead
            ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
            tree.ContainerPrepared += PrepareRow;
            tree.SelectionChanged += (_, _) =>
            {
                if (!isUpdating && tree.SelectedItem is Node { File: SourceFile file }) vm.Open(file);
            };

            // Also when it is clicked again
            tree.Tapped += (_, _) =>
            {
                if (tree.SelectedItem is Node { File: { Kind: FileKind.Script } file } && file.Path == vm.Opened?.Path) vm.Open(file);
            };

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"),
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        Margin = new(0, 6, 8, 6),
                        Children = { Palette.CreateTitle("Files").Col(0), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 }.With(add, open).Col(1) },
                    }.Row(0),
                    search.Row(1),
                    error.Row(2),
                    new Panel { Children = { tree, hint } }.Row(3),
                },
            };

            void Update()
            {
                KeepFocus();
                isUpdating = true;
                UpdateProject();
                // The project always comes first
                if (project.Children.Count == 0) roots.Remove(project);
                else if (!roots.Contains(project)) roots.Insert(0, project);
                hint.IsVisible = roots.Count == 0;
                hint.Text = search.IsFiltering && (vm.ProjectFiles.Count > 0 || completeFolder is not null) ? "Nothing was found"
                    : "Drop videos, sounds, pictures or scripts here, or open a folder, for example your vault of Obsidian.";
                isUpdating = false;
                UpdateSelection();
            }
            void ShowFolder()
            {
                KeepFocus();
                isUpdating = true;
                // Its node does not exist anymore
                tree.SelectedItem = null;
                if (folder is not null) roots.Remove(folder);
                folder = completeFolder is null || !search.IsFiltering ? unfilteredFolder : Filter(completeFolder, isSearch: true);
                // Shows where the file is that was found, the arrow keys go on from there
                if (folder is not null && vm.Opened is SourceFile opened && !vm.IsInProject(opened)) Expand(folder, opened.Path);
                if (folder is not null) roots.Add(folder);
                isUpdating = false;
                Update();
            }
            void UpdateFolder()
            {
                completeFolder = vm.Folder is null ? null : CreateFolder(vm.Folder);
                unfilteredFolder = completeFolder is null ? null : Filter(completeFolder, isSearch: false) ?? completeFolder;
                ShowFolder();
            }
            void UpdateError()
            {
                error.Text = vm.Error;
                error.IsVisible = vm.Error is not null;
            }
            search.Changed += ShowFolder;
            vm.ListChanged += Update;
            vm.FolderChanged += UpdateFolder;
            vm.OpenedChanged += UpdateSelection;
            vm.ErrorChanged += UpdateError;
            UpdateFolder();
            UpdateError();
        }

        // Nodes that remain are kept, so that their rows do not have to be created again
        private void UpdateProject()
        {
            var nodes = vm.ProjectFiles.Select(file => project.Children.FirstOrDefault(x => x.File == file)
                ?? new Node(file == FilesViewModel.ProjectScript ? "Script" : file.Name, file)).Where(IsFound).ToArray();
            if (nodes.SequenceEqual(project.Children)) return;
            foreach (var node in project.Children.Except(nodes).ToArray()) project.Children.Remove(node);
            for (int i = 0; i < nodes.Length; i++)
            {
                if (i < project.Children.Count && project.Children[i] == nodes[i]) continue;
                project.Children.Remove(nodes[i]);
                project.Children.Insert(i, nodes[i]);
            }
        }

        private bool IsFound(Node node) => search.Matches(node.File!.Kind, node.Name);

        /// <returns>true if the file is in it</returns>
        private static bool Expand(Node node, string path)
        {
            if (node.File is not null) return node.File.Path == path;
            if (!node.Children.Any(x => Expand(x, path))) return false;
            return node.IsExpanded = true;
        }

        /// <param name="isSearch">false to keep all files</param>
        /// <returns>The files that were found and their folders, null without any</returns>
        private Node? Filter(Node node, bool isSearch)
        {
            var count = 0;
            var folders = new List<Node>();
            Node? Copy(Node old)
            {
                var result = new Node(old.Name);
                folders.Add(result);
                var files = 0;
                foreach (var child in old.Children)
                {
                    if (child.File is null)
                    {
                        if (Copy(child) is Node copy) result.Children.Add(copy);
                    }
                    else if (!isSearch || IsFound(child))
                    {
                        if (++files <= MaximumFiles) result.Children.Add(child);
                        count++;
                    }
                }
                if (files > MaximumFiles) result.Children.Add(new Node($"{files - MaximumFiles} more, use the search to find them"));
                return result.Children.Count > 0 ? result : null;
            }

            var found = Copy(node);
            foreach (var item in folders) item.IsExpanded = item == found || isSearch && count <= MaximumFiles;
            return found;
        }

        // The rows are created again after a search, the folders that were open before are still open then
        private void PrepareRow(object? sender, ContainerPreparedEventArgs e)
        {
            var row = (TreeViewItem)e.Container;
            row.ContainerPrepared -= PrepareRow;
            row.PropertyChanged -= SaveExpanded;
            row.ContainerPrepared += PrepareRow;
            if (((ItemsControl)sender!).Items[e.Index] is not Node node) return;
            row.IsExpanded = node.IsExpanded;
            row.Tag = node;
            row.PropertyChanged += SaveExpanded;
        }

        private static void SaveExpanded(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == TreeViewItem.IsExpandedProperty && sender is TreeViewItem { Tag: Node node } row) node.IsExpanded = row.IsExpanded;
        }

        // Without it the focus would move to the menu when the row with the focus is removed
        private void KeepFocus()
        {
            if (!tree.IsKeyboardFocusWithin) return;
            Dispatcher.UIThread.Post(() =>
            {
                // The selected file can be hidden by the search
                var row = tree.SelectedItem is object selected ? tree.TreeContainerFromItem(selected) : null;
                row ??= roots.Count > 0 ? tree.TreeContainerFromItem(roots[0]) : null;
                if (row is not null) row.Focus();
                else search.FocusText();
            }, DispatcherPriority.Loaded);
        }

        // The same file can be in the project and in the folder, the selected one of them stays selected
        private void UpdateSelection()
        {
            var path = vm.Opened?.Path;
            if (path is not null && tree.SelectedItem is Node { File: SourceFile selected } && selected.Path == path) return;
            isUpdating = true;
            tree.SelectedItem = path is null ? null : roots.Select(x => Find(x, path)).FirstOrDefault(x => x is not null);
            isUpdating = false;
        }

        private static Node? Find(Node node, string path)
            => node.File?.Path == path ? node : node.Children.Select(x => Find(x, path)).FirstOrDefault(x => x is not null);

        #region Rows

        private Control CreateRow(Node node)
        {
            if (node == project) return CreateRoot(node.Name);
            if (node == folder)
            {
                var reload = Palette.CreateButton("↻", "Read the folder again", () =>
                {
                    if (vm.Folder is SourceFolder opened) _ = vm.OpenFolder(opened.Path);
                });
                var row = new DockPanel { Background = Brushes.Transparent, Children = { reload, CreateRoot(node.Name) } };
                DockPanel.SetDock(reload, Dock.Right);
                ToolTip.SetTip(row, vm.Folder?.Path);
                return row;
            }

            Control content;
            if (node.File is { Kind: FileKind.Video } video && project.Children.Contains(node)) content = new VideoRow(videos, video.Path, node.Name);
            else
            {
                var name = new TextBlock { Text = node.Name, FontSize = 12, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                if (node.File is null) return name;
                content = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*"), Children = { CreateIcon(node.File.Kind).Col(0), name.Col(1) } };
            }
            if (node.File == FilesViewModel.ProjectScript) return content;
            ToolTip.SetTip(content, node.File.Path);
            // The menu also belongs to the empty space next to the name
            var isInProject = project.Children.Contains(node);
            var item = new MenuItem { Header = isInProject ? "Remove from project" : "Add to project" };
            item.Click += (_, _) =>
            {
                if (isInProject) vm.Remove(node.File);
                else vm.Add([node.File.Path]);
            };
            return new Border { Background = Brushes.Transparent, Child = content, ContextMenu = new ContextMenu { Items = { item } } };
        }

        private static TextBlock CreateRoot(string name) => new()
        {
            Text = name,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.DimText,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        private static Viewbox CreateIcon(FileKind kind) => new()
        {
            Width = 15,
            Height = 15,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new Path
            {
                Data = Geometry.Parse("M0,0 M20,20 " + kind switch
                {
                    FileKind.Picture => "M2,3 H18 V17 H2 Z M2,14 L7,9 L11,13 L14,10 L18,14 M13,6.5 H14",
                    FileKind.Video => "M2,3 H18 V17 H2 Z M8,7 L13,10 L8,13 Z",
                    FileKind.Audio => "M3,8 V12 M6.5,5 V15 M10,2 V18 M13.5,6 V14 M17,8 V12",
                    _ => "M4,2 H16 V18 H4 Z M7,6 H13 M7,10 H13 M7,14 H11",
                }),
                Width = 20,
                Height = 20,
                Stroke = Palette.DimText,
                StrokeThickness = 1.5,
            },
        };

        #endregion

        private static Node CreateFolder(SourceFolder source)
        {
            var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(source.Path));
            // Drives do not have a name
            var root = new Node(name == "" ? source.Path : name) { IsExpanded = true };
            var folders = new Dictionary<string, List<Node>> { [""] = [] };
            var nodes = new Dictionary<string, Node> { [""] = root };
            List<Node> GetChildren(string path)
            {
                if (folders.TryGetValue(path, out var children)) return children;
                var end = path.LastIndexOf('/');
                nodes.Add(path, new Node(path[(end + 1)..]));
                folders.Add(path, children = []);
                GetChildren(end < 0 ? "" : path[..end]).Add(nodes[path]);
                return children;
            }

            foreach (var file in source.Files) GetChildren(file.Folder).Add(new Node(file.Name, file));
            foreach (var (path, children) in folders)
            {
                foreach (var child in children.OrderBy(x => x.File is not null).ThenBy(x => x.File?.Kind).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    nodes[path].Children.Add(child);
                }
            }
            return root;
        }

        private async void SelectFiles()
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add files",
                AllowMultiple = true,
                FileTypeFilter = [FileTypes.All],
            });
            vm.Add(files.Select(x => x.TryGetLocalPath()).OfType<string>());
        }

        private async void SelectFolder()
        {
            var folders = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open folder" });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is string path) await vm.OpenFolder(path);
        }
    }
}
