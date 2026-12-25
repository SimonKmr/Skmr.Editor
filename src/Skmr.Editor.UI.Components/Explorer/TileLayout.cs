using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.UI.Components.Explorer
{
    /// <summary>The items of every section as large pictures. The sections can be closed.</summary>
    internal class TileLayout : UserControl, IExplorerLayout
    {
        // More of them would take too long to create
        private const int MaximumItems = 200;

        private readonly IExplorer explorer;
        private readonly SearchBar search;
        private readonly StackPanel sections = new() { Margin = new(8, 0, 0, 12) };
        private readonly HashSet<IExplorerSection> closed = [];
        private readonly List<Tile> tiles = [];

        public bool IsEmpty => sections.Children.Count == 0;
        public bool IsSelectionVisible => tiles.Any(x => x.IsEffectivelyVisible && explorer.IsSelected(x.Item));
        public bool IsFolderFocused => false;

        public TileLayout(IExplorer explorer, SearchBar search)
        {
            this.explorer = explorer;
            this.search = search;
            Content = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sections };
            explorer.SelectionChanged += UpdateSelection;
            explorer.DetailsChanged += () =>
            {
                foreach (var tile in tiles) tile.Update();
            };
        }

        public void Update(bool isSearch)
        {
            sections.Children.Clear();
            tiles.Clear();
            closed.IntersectWith(explorer.Sections);
            foreach (var section in explorer.Sections)
            {
                var items = section.Items.Where(x => x.Category is not null && search.Matches(x)).ToArray();
                if (items.Length > 0 || section.IsVisibleWhenEmpty && !search.IsFiltering) sections.Children.Add(CreateSection(section, items));
            }
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            var selected = tiles.FirstOrDefault(x => explorer.IsSelected(x.Item));
            foreach (var tile in tiles) tile.IsSelected = tile == selected;
        }

        private StackPanel CreateSection(IExplorerSection section, IReadOnlyList<IExplorerItem> items)
        {
            // Without the space after the last one three of them fit into a row
            var list = new WrapPanel();
            foreach (var item in items.Take(MaximumItems))
            {
                var tile = new Tile(explorer, item) { Margin = new(-2, 0, 6, 8) };
                tiles.Add(tile);
                list.Children.Add(tile);
            }

            var toggle = Palette.CreateButton("", section.ToolTip, () => { });
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.FontWeight = FontWeight.SemiBold;
            toggle.Padding = new(0, 2);
            var more = Row.CreateName($"{items.Count - MaximumItems} more, use the search to find them");
            more.Foreground = Palette.DimText;
            void Update()
            {
                list.IsVisible = !closed.Contains(section);
                more.IsVisible = list.IsVisible && items.Count > MaximumItems;
                toggle.Content = $"{(list.IsVisible ? "▾" : "▸")}  {section.Name}";
            }
            toggle.Click += (_, _) =>
            {
                if (!closed.Remove(section)) closed.Add(section);
                Update();
            };
            Update();

            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(0, 0, 16, 0) };
            if (section.Command is { } command)
            {
                var button = Palette.CreateButton(command.Name, command.ToolTip, command.Run);
                button.Background = Palette.Item;
                button.FontSize = 11;
                right.Children.Add(button);
            }
            right.Children.Add(new TextBlock { Text = $"{items.Count}", FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center });
            return new StackPanel
            {
                Children =
                {
                    new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new(0, 4), Children = { toggle.Col(0), right.Col(1) } },
                    list,
                    more,
                },
            };
        }
    }
}
