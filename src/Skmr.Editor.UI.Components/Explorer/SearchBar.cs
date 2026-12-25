using Avalonia.Controls;
using Avalonia.Layout;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.UI.Components.Explorer
{
    /// <summary>A text box to search for names, and a button for every category to show only that one</summary>
    internal class SearchBar : StackPanel
    {
        private readonly TextBox search = new() { Watermark = "Search", FontSize = 11, MinHeight = 0, Height = 24, Padding = new(6, 2), VerticalContentAlignment = VerticalAlignment.Center };

        /// <summary>null for all</summary>
        public ExplorerCategory? Category { get; private set; }

        /// <summary>What was typed, can be empty</summary>
        public string Text { get; private set; } = "";

        /// <summary>false if everything is shown</summary>
        public bool IsFiltering => Text != "" || Category is not null;

        public event Action? Changed;

        public SearchBar(IReadOnlyList<ExplorerCategory> categories)
        {
            var filters = new WrapPanel();
            var updates = new List<Action>();
            void Update()
            {
                foreach (var update in updates) update();
            }
            void AddFilter(string text, ExplorerCategory? category)
            {
                var button = Palette.CreateButton(text, null, () =>
                {
                    if (category == Category) return;
                    Category = category;
                    Update();
                    Changed?.Invoke();
                });
                button.FontSize = 11;
                button.Margin = new(0, 0, 4, 4);
                filters.Children.Add(button);
                updates.Add(() =>
                {
                    button.Background = category == Category ? Palette.Accent : Palette.Item;
                    button.Foreground = category == Category ? Palette.Track : Palette.Text;
                });
            }
            AddFilter("All", null);
            foreach (var category in categories) AddFilter(category.Name, category);
            Update();

            search.TextChanged += (_, _) =>
            {
                var text = (search.Text ?? "").Trim();
                if (text == Text) return;
                Text = text;
                Changed?.Invoke();
            };
            Spacing = 6;
            Children.Add(search);
            Children.Add(filters);
        }

        public void FocusText() => search.Focus();

        /// <param name="item">Not a folder</param>
        public bool Matches(IExplorerItem item)
            => (Category is null || item.Category == Category) && item.Name.Contains(Text, StringComparison.CurrentCultureIgnoreCase);
    }
}
