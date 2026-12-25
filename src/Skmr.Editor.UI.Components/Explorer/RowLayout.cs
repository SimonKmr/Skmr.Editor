using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Skmr.Editor.UI.Components.Explorer
{
    /// <summary>The sections, folders and items as a tree</summary>
    internal class RowLayout : UserControl, IExplorerLayout
    {
        // More rows would take too long to create. Folders with more items show the first ones, and with more results the folders stay closed.
        private const int MaximumItems = 200;

        /// <param name="item">null for a section, and for the note that there are more items</param>
        private class Node(string name, IExplorerItem? item = null, IExplorerSection? section = null)
        {
            public string Name => name;
            public IExplorerItem? Item => item;
            public IExplorerSection? Section => section;
            public bool IsFolder => item is null || item.Category is null;
            public ObservableCollection<Node> Children { get; } = [];
            public bool IsExpanded { get; set; }
        }

        private class SectionRows(IExplorerSection section)
        {
            public IExplorerSection Section => section;
            public Node Root { get; } = new(section.Name, section: section) { IsExpanded = true };
            public IReadOnlyList<IExplorerItem>? Items { get; set; }

            /// <summary>The folders without a search, they are kept because the user opened some of them</summary>
            public Dictionary<IExplorerItem, Node?> AllFolders { get; } = [];

            /// <summary>The folders with results of the current search</summary>
            public Dictionary<IExplorerItem, Node?> FoundFolders { get; } = [];
        }

        private readonly IExplorer explorer;
        private readonly SearchBar search;
        private readonly TreeView tree;
        private readonly ObservableCollection<Node> roots = [];
        private List<SectionRows> sections = [];
        private bool isUpdating;

        public bool IsEmpty => roots.Count == 0;
        public bool IsSelectionVisible => tree.SelectedItem is Node { IsFolder: false } node && explorer.IsSelected(node.Item!);
        public bool IsFolderFocused => tree.SelectedItem is Node { IsFolder: true } && tree.IsKeyboardFocusWithin;

        public RowLayout(IExplorer explorer, SearchBar search)
        {
            this.explorer = explorer;
            this.search = search;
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
                // The event is also raised by another click on the same row
                if (!isUpdating && tree.SelectedItem is Node { IsFolder: false } node && !explorer.IsSelected(node.Item!)) explorer.Select(node.Item!);
            };
            object? pressed = null;
            tree.AddHandler(PointerPressedEvent, (_, _) => pressed = tree.SelectedItem, RoutingStrategies.Tunnel);
            tree.Tapped += (_, e) =>
            {
                // It was selected before the click
                if (tree.SelectedItem == pressed && IsSelectedRow(e)) explorer.SelectAgain(((Node)tree.SelectedItem!).Item!);
            };
            tree.DoubleTapped += (_, e) =>
            {
                if (!IsSelectedRow(e)) return;
                var item = ((Node)tree.SelectedItem!).Item!;
                explorer.SelectAgain(item);
                item.Open();
            };
            explorer.SelectionChanged += UpdateSelection;
            Content = tree;
        }

        // Not the arrow of a folder, for example
        private bool IsSelectedRow(TappedEventArgs e)
            => IsSelectionVisible && (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext == tree.SelectedItem;

        public void Update(bool isSearch)
        {
            KeepFocus();
            isUpdating = true;
            // The rows of the folders are created again
            var isRebuilt = isSearch;
            var old = sections;
            sections = [.. explorer.Sections.Select(x => old.FirstOrDefault(y => y.Section.Equals(x)) ?? new SectionRows(x))];
            foreach (var section in sections)
            {
                if (isSearch) section.FoundFolders.Clear();
                if (section.Section.Items == section.Items) continue;
                section.Items = section.Section.Items;
                isRebuilt |= section.AllFolders.Count > 0 || section.Items.Any(x => x.Category is null);
                section.AllFolders.Clear();
                section.FoundFolders.Clear();
            }

            var children = sections.Select(CreateChildren).ToArray();
            if (isRebuilt)
            {
                tree.SelectedItem = null;
                // Shows where the selected item is, the arrow keys go on from there
                children.SelectMany(x => x).FirstOrDefault(Expand);
            }
            for (int i = 0; i < sections.Count; i++) Replace(sections[i].Root.Children, children[i]);
            Replace(roots, [.. sections.Where(x => x.Root.Children.Count > 0 || x.Section.IsVisibleWhenEmpty && !search.IsFiltering).Select(x => x.Root)]);
            isUpdating = false;
            UpdateSelection();
        }

        // Nodes that remain are kept, so that their rows do not have to be created again
        private static void Replace(ObservableCollection<Node> list, IReadOnlyList<Node> nodes)
        {
            if (nodes.SequenceEqual(list)) return;
            foreach (var node in list.Except(nodes).ToArray()) list.Remove(node);
            for (int i = 0; i < nodes.Count; i++)
            {
                if (i < list.Count && list[i] == nodes[i]) continue;
                list.Remove(nodes[i]);
                list.Insert(i, nodes[i]);
            }
        }

        /// <returns>true if the selected item is in it</returns>
        private bool Expand(Node node)
        {
            if (!node.IsFolder) return explorer.IsSelected(node.Item!);
            return node.Children.Any(Expand) && (node.IsExpanded = true);
        }

        private List<Node> CreateChildren(SectionRows section)
        {
            var folders = search.IsFiltering ? section.FoundFolders : section.AllFolders;
            var oldNodes = section.Root.Children.Where(x => !x.IsFolder).DistinctBy(x => x.Item!).ToDictionary(x => x.Item!);
            var isExpanded = search.IsFiltering && Count(section.Items!) <= MaximumItems;

            List<Node> Create(IReadOnlyList<IExplorerItem> items, bool isRoot)
            {
                var result = new List<Node>();
                var count = 0;
                foreach (var item in items)
                {
                    if (item.Category is not null)
                    {
                        if (IsFound(item) && ++count <= MaximumItems) result.Add(isRoot && oldNodes.Remove(item, out var old) ? old : new Node(item.Name, item));
                        continue;
                    }
                    if (!isRoot || !folders.TryGetValue(item, out var folder))
                    {
                        folder = new Node(item.Name, item) { IsExpanded = isExpanded };
                        foreach (var child in Create(item.Items, isRoot: false)) folder.Children.Add(child);
                        if (folder.Children.Count == 0) folder = null;
                        if (isRoot) folders[item] = folder;
                    }
                    if (folder is not null) result.Add(folder);
                }
                if (count > MaximumItems) result.Add(new Node($"{count - MaximumItems} more, use the search to find them"));
                return result;
            }
            return Create(section.Items!, isRoot: true);
        }

        private int Count(IReadOnlyList<IExplorerItem> items) => items.Sum(x => x.Category is null ? Count(x.Items) : IsFound(x) ? 1 : 0);

        private bool IsFound(IExplorerItem item) => !search.IsFiltering || search.Matches(item);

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
                // The selected item can be hidden by the search
                var row = tree.SelectedItem is object selected ? tree.TreeContainerFromItem(selected) : null;
                row ??= roots.Count > 0 ? tree.TreeContainerFromItem(roots[0]) : null;
                if (row is not null) row.Focus();
                else search.FocusText();
            }, DispatcherPriority.Loaded);
        }

        // The same item can be there several times, the selected one of them stays selected
        private void UpdateSelection()
        {
            if (IsSelectionVisible) return;
            isUpdating = true;
            tree.SelectedItem = roots.Select(Find).FirstOrDefault(x => x is not null);
            isUpdating = false;
        }

        private Node? Find(Node node)
            => node.IsFolder ? node.Children.Select(Find).FirstOrDefault(x => x is not null) : explorer.IsSelected(node.Item!) ? node : null;

        private Control CreateRow(Node node)
        {
            if (node.Section is not { } section) return node.IsFolder ? Row.CreateName(node.Name) : new Row(explorer, node.Item!);

            var name = Row.CreateName(node.Name);
            name.FontWeight = FontWeight.SemiBold;
            name.Foreground = Palette.DimText;
            var row = new DockPanel { Background = Brushes.Transparent };
            if (section.Command is { } command)
            {
                var button = Palette.CreateButton(command.Name, command.ToolTip, command.Run);
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
            }
            row.Children.Add(name);
            if (section.ToolTip is not null) ToolTip.SetTip(row, section.ToolTip);
            return row;
        }
    }
}
