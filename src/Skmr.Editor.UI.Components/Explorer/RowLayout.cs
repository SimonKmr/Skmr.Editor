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
            private (string, string?, string?, string?) header = GetHeader(section);

            public IExplorerSection Section => section;
            public IReadOnlyList<IExplorerItem>? Items { get; set; }

            /// <summary>Without a search, they are kept because the user opened and closed some of them</summary>
            public Rows All { get; private set; } = new(section, true);

            /// <summary>With the results of the current search</summary>
            public Rows Found { get; set; } = new(section, true);

            /// <returns>true if the heading changed</returns>
            public bool UpdateHeader()
            {
                if (header == GetHeader(section)) return false;
                header = GetHeader(section);
                All = new(section, All.Root.IsExpanded);
                Found = new(section, Found.Root.IsExpanded);
                return true;
            }

            private static (string, string?, string?, string?) GetHeader(IExplorerSection section)
                => (section.Name, section.ToolTip, section.Command?.Name, section.Command?.ToolTip);
        }

        private class Rows(IExplorerSection section, bool isExpanded)
        {
            public Node Root { get; } = new(section.Name, section: section) { IsExpanded = isExpanded };

            /// <summary>The ones directly in the section, null if nothing in it is shown</summary>
            public Dictionary<IExplorerItem, Node?> Folders { get; } = [];
        }

        private readonly IExplorer explorer;
        private readonly SearchBar search;
        private readonly TreeView tree;
        private readonly ObservableCollection<Node> roots = [];
        private List<SectionRows> sections = [];
        private bool isUpdating;

        public bool IsEmpty => roots.Count == 0;
        public bool IsSelectionVisible => HasSelection && roots.Any(x => Contains(x, (Node)tree.SelectedItem!, onlyExpanded: true));
        public bool IsFolderFocused => tree.SelectedItem is Node { IsFolder: true } && tree.IsKeyboardFocusWithin;

        /// <summary>The selected row shows the selected item, but its folder can be closed.</summary>
        private bool HasSelection => tree.SelectedItem is Node { IsFolder: false } node && explorer.IsSelected(node.Item!);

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
                if (isUpdating || tree.SelectedItem is not Node { IsFolder: false } node || explorer.IsSelected(node.Item!)) return;
                explorer.Select(node.Item!);
                // The rows can be updated meanwhile, and the same item can be in another row
                if (tree.SelectedItem != node && explorer.IsSelected(node.Item!) && roots.Any(x => Contains(x, node))) SelectRow(node);
            };
            var wasSelected = false;
            tree.AddHandler(PointerPressedEvent, (_, e) => wasSelected = GetNode(e) is { IsFolder: false } node && explorer.IsSelected(node.Item!), RoutingStrategies.Tunnel);
            tree.Tapped += (_, e) =>
            {
                if (wasSelected && IsSelectedRow(e)) explorer.SelectAgain(((Node)tree.SelectedItem!).Item!);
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

        // Not the arrow of a folder, for example, or the buttons in a row
        private bool IsSelectedRow(RoutedEventArgs e) => HasSelection && (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is null && GetNode(e) == tree.SelectedItem;

        private static Node? GetNode(RoutedEventArgs e) => (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as Node;

        private static bool Contains(Node node, Node searched, bool onlyExpanded = false)
            => node == searched || (!onlyExpanded || node.IsExpanded) && node.Children.Any(x => Contains(x, searched, onlyExpanded));

        public void Update(bool isSearch)
        {
            var old = sections;
            sections = [.. explorer.Sections.Select(x => old.FirstOrDefault(y => y.Section.Equals(x)) ?? new SectionRows(x))];
            // The rows of the folders are created again
            var isRebuilt = isSearch || !sections.SequenceEqual(old);
            var isChanged = isRebuilt;
            foreach (var section in sections)
            {
                // Its heading is open, even if the user closed the one with all items
                if (isSearch) section.Found = new(section.Section, true);
                if (section.UpdateHeader()) isRebuilt = isChanged = true;
                if (section.Section.Items == section.Items) continue;
                isChanged = true;
                section.Items = section.Section.Items;
                isRebuilt |= section.All.Folders.Count > 0 || section.Items.Any(x => x.Category is null);
                section.All.Folders.Clear();
                section.Found.Folders.Clear();
            }
            // For example only the error, the selection can be about to change then
            if (!isChanged) return;

            KeepFocus();
            isUpdating = true;
            var rows = sections.Select(x => search.IsFiltering ? x.Found : x.All).ToArray();
            var children = sections.Zip(rows, CreateChildren).ToArray();
            if (isRebuilt)
            {
                tree.SelectedItem = null;
                // Shows where the selected item is, the arrow keys go on from there
                children.SelectMany(x => x).FirstOrDefault(Expand);
            }
            for (int i = 0; i < sections.Count; i++) Replace(rows[i].Root.Children, children[i]);
            Replace(roots, [.. rows.Select(x => x.Root).Where(x => x.Children.Count > 0 || x.Section!.IsVisibleWhenEmpty && !search.IsFiltering)]);
            // The tree keeps rows selected that were removed
            if (tree.SelectedItem is Node selected && !roots.Any(x => Contains(x, selected))) tree.SelectedItem = null;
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

        private List<Node> CreateChildren(SectionRows section, Rows rows)
        {
            var folders = rows.Folders;
            // Equal items need different nodes
            var used = new HashSet<Node>();
            var oldNodes = rows.Root.Children.Where(x => !x.IsFolder).DistinctBy(x => x.Item!).ToDictionary(x => x.Item!);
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
                    if (!isRoot || !folders.TryGetValue(item, out var folder) || folder is not null && !used.Add(folder))
                    {
                        folder = new Node(item.Name, item) { IsExpanded = isExpanded };
                        foreach (var child in Create(item.Items, isRoot: false)) folder.Children.Add(child);
                        if (folder.Children.Count == 0) folder = null;
                        if (isRoot && folders.TryAdd(item, folder) && folder is not null) used.Add(folder);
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
                if (row?.IsEffectivelyVisible != true) row = roots.Count > 0 ? tree.TreeContainerFromItem(roots[0]) : null;
                if (row is not null) row.Focus();
                else search.FocusText();
            }, DispatcherPriority.Loaded);
        }

        // The same item can be there several times, the selected one of them stays selected
        private void UpdateSelection()
        {
            if (!HasSelection) SelectRow(roots.Select(Find).FirstOrDefault(x => x is not null));
        }

        private void SelectRow(Node? node)
        {
            isUpdating = true;
            tree.SelectedItem = node;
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
                var button = Palette.CreateButton(command.Name, command.ToolTip, () => section.Command?.Run());
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
            }
            row.Children.Add(name);
            if (section.ToolTip is not null) ToolTip.SetTip(row, section.ToolTip);
            return row;
        }
    }
}
