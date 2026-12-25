using Avalonia.Controls;
using Avalonia.Layout;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>A text box to search for names, and a button for every kind to show only that one</summary>
    internal class SearchBar<T> : StackPanel where T : struct, Enum
    {
        private readonly TextBox search = new() { Watermark = "Search", FontSize = 11, MinHeight = 0, Height = 24, Padding = new(6, 2), VerticalContentAlignment = VerticalAlignment.Center };

        /// <summary>null for all</summary>
        public T? Kind { get; private set; }

        /// <summary>What was typed, can be empty</summary>
        public string Text { get; private set; } = "";

        /// <summary>false if everything is shown</summary>
        public bool IsFiltering => Text != "" || Kind is not null;

        public event Action? Changed;

        public SearchBar(params (T Kind, string Name)[] kinds)
        {
            var filters = new WrapPanel();
            var updates = new List<Action>();
            void Update()
            {
                foreach (var update in updates) update();
            }
            void AddFilter(string text, T? kind)
            {
                var button = Palette.CreateButton(text, null, () =>
                {
                    if (Equals(kind, Kind)) return;
                    Kind = kind;
                    Update();
                    Changed?.Invoke();
                });
                button.FontSize = 11;
                button.Margin = new(0, 0, 4, 4);
                filters.Children.Add(button);
                updates.Add(() =>
                {
                    button.Background = Equals(kind, Kind) ? Palette.Accent : Palette.Item;
                    button.Foreground = Equals(kind, Kind) ? Palette.Track : Palette.Text;
                });
            }
            AddFilter("All", null);
            foreach (var (kind, name) in kinds) AddFilter(name, kind);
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

        public bool Matches(T kind, string name)
            => (Kind is null || Equals(kind, Kind)) && name.Contains(Text, StringComparison.CurrentCultureIgnoreCase);
    }
}
