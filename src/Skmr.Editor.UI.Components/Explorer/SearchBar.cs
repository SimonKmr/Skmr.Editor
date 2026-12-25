using Avalonia.Controls;
using Avalonia.Layout;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.UI.Components.Explorer
{
    /// <summary>A text box to search for names, and buttons for every category and tag to show only that one</summary>
    internal class SearchBar : StackPanel
    {
        private readonly TextBox search = new() { Watermark = "Search", FontSize = 11, MinHeight = 0, Height = 24, Padding = new(6, 2), VerticalContentAlignment = VerticalAlignment.Center };

        // More would take the space of the list, the search finds the others
        private const int MaximumTags = 12;

        /// <summary>null for all</summary>
        public ExplorerCategory? Category { get; private set; }

        /// <summary>null for all</summary>
        public string? ItemTag { get; private set; }

        /// <summary>What was typed, can be empty</summary>
        public string Text { get; private set; } = "";

        /// <summary>false if everything is shown</summary>
        public bool IsFiltering => Text != "" || Category is not null || ItemTag is not null;

        public event Action? Changed;

        public SearchBar(IExplorer explorer)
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
                updates.Add(() => Palette.SetAccent(button, category == Category));
            }
            AddFilter("All", null);
            foreach (var category in explorer.Categories) AddFilter(category.Name, category);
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

            var tags = new WrapPanel();
            void UpdateTags()
            {
                tags.Children.Clear();
                foreach (var tag in explorer.Tags.Take(MaximumTags).Union(ItemTag is null ? [] : [ItemTag]))
                {
                    var button = Palette.CreateChip(tag, null, () => SetTag(tag == ItemTag ? null : tag));
                    if (tag == ItemTag) Palette.SetAccent(button);
                    tags.Children.Add(button);
                }
                tags.IsVisible = tags.Children.Count > 0;
            }
            void SetTag(string? tag)
            {
                ItemTag = tag;
                UpdateTags();
                Changed?.Invoke();
            }
            explorer.TagsChanged += () =>
            {
                if (ItemTag is not null && !explorer.Tags.Contains(ItemTag)) ItemTag = null;
                else if (!IsFiltering)
                {
                    UpdateTags();
                    return;
                }
                // Other items are found
                SetTag(ItemTag);
            };
            Children.Add(tags);
            UpdateTags();
        }

        public void FocusText() => search.Focus();

        /// <param name="item">Not a folder</param>
        public bool Matches(IExplorerItem item)
            => (Category is null || item.Category == Category) && (ItemTag is null || item.Tags.Contains(ItemTag, StringComparer.CurrentCultureIgnoreCase))
                && (item.Name.Contains(Text, StringComparison.CurrentCultureIgnoreCase) || item.Tags.Concat(item.Keywords).Any(x => x.Contains(Text, StringComparison.CurrentCultureIgnoreCase)));
    }
}
