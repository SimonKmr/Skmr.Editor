using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using System.Linq;

namespace Skmr.Editor.UI.Components.Explorer
{
    public enum ExplorerLayout
    {
        /// <summary>Large pictures next to each other</summary>
        Tiles,

        /// <summary>Below each other, with folders. The arrow keys can be used.</summary>
        Rows,
    }

    /// <summary>A list in which the user searches for something, by its name or its category. What it shows is an <see cref="IExplorer"/>.</summary>
    public class ExplorerView : UserControl
    {
        private readonly IExplorerLayout layout;

        /// <summary>The selected item is visible and selected in the list. Otherwise a search hides it, or a folder is selected.</summary>
        public bool IsSelectionVisible => layout.IsSelectionVisible;

        /// <summary>The keys belong to a folder in the list, for example to open it</summary>
        public bool IsFolderFocused => layout.IsFolderFocused;

        public ExplorerView(IExplorer explorer, ExplorerLayout layout)
        {
            var search = new SearchBar(explorer.Categories) { Margin = new(8, 0, 8, 4) };
            this.layout = layout == ExplorerLayout.Tiles ? new TileLayout(explorer, search) : new RowLayout(explorer, search);
            var list = (Control)this.layout;

            var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var command in explorer.Commands)
            {
                var button = Palette.CreateButton(command.Name, command.ToolTip, command.Run);
                button.Background = Palette.Item;
                commands.Children.Add(button);
            }
            var error = new TextBlock { FontSize = 12, Foreground = Palette.Error, Margin = new(8, 0, 8, 6), TextWrapping = TextWrapping.Wrap };
            var hint = new TextBlock { FontSize = 12, Foreground = Palette.DimText, Margin = new(8, 8, 16, 8), TextWrapping = TextWrapping.Wrap };

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*"),
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        MinHeight = 34,
                        Margin = new(0, 0, 8, 2),
                        Children = { Palette.CreateTitle(explorer.Title ?? "").Col(0), commands.Col(1) },
                        IsVisible = explorer.Title is not null || explorer.Commands.Count > 0,
                    }.Row(0),
                    search.Row(1),
                    error.Row(2),
                    hint.Row(3),
                    list.Row(4),
                },
            };

            void Update(bool isSearch)
            {
                this.layout.Update(isSearch);
                error.Text = explorer.Error;
                error.IsVisible = error.Text is not null;
                hint.Text = GetHint();
                hint.IsVisible = hint.Text is not null;
            }
            string? GetHint()
            {
                if (!search.IsFiltering) return explorer.Hint;
                if (!this.layout.IsEmpty) return null;
                // There can not be any results without items of the category
                var hint = search.Text == "" || explorer.Sections.All(x => x.Items.Count == 0) ? explorer.Hint : null;
                return hint ?? "Nothing was found";
            }
            search.Changed += () => Update(isSearch: true);
            explorer.Changed += () => Update(isSearch: false);
            Update(isSearch: true);
        }
    }

    /// <summary>Shows the items that match the search.</summary>
    internal interface IExplorerLayout
    {
        bool IsEmpty { get; }
        bool IsSelectionVisible { get; }
        bool IsFolderFocused { get; }

        /// <param name="isSearch">The search changed, otherwise the sections</param>
        void Update(bool isSearch);
    }
}
