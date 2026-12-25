using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Explorer
{
    /// <summary>Everything in the project that can be added to the video, sorted by its kind</summary>
    internal class ExplorerControl : UserControl
    {
        private static readonly (ExplorerKind Kind, string Name)[] kinds =
        [
            (ExplorerKind.MotionGraphics, "Motion graphics"),
            (ExplorerKind.Videos, "Videos"),
            (ExplorerKind.Audio, "Audio"),
            (ExplorerKind.Pictures, "Pictures"),
        ];

        private readonly MainViewModel vm;
        private readonly ClipTimelineControl timeline;
        private readonly SearchBar<ExplorerKind> search;
        private readonly StackPanel sections = new() { Margin = new(8, 0, 0, 12) };
        private readonly HashSet<ExplorerKind> closed = [];
        private readonly List<ExplorerTile> tiles = [];
        private ExplorerItem? selected;

        public ExplorerControl(MainViewModel vm, ClipTimelineControl timeline)
        {
            this.vm = vm;
            this.timeline = timeline;

            search = new([.. kinds.OrderBy(x => x.Kind == ExplorerKind.MotionGraphics)]);
            search.Changed += Rebuild;

            var title = Palette.CreateTitle("Explorer");
            title.Margin = new(0, 10, 0, 6);
            Width = 366;
            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children =
                {
                    new StackPanel { Spacing = 6, Margin = new(8, 0, 8, 4), Children = { title, search } }.Row(0),
                    new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sections }.Row(1),
                },
            };

            vm.Explorer.ItemsChanged += Rebuild;
            vm.Explorer.Loaded += () =>
            {
                foreach (var tile in tiles) tile.Refresh();
            };
            Rebuild();
        }

        private void Rebuild()
        {
            sections.Children.Clear();
            tiles.Clear();
            foreach (var (kind, name) in kinds)
            {
                var items = vm.Explorer.Items.Where(x => x.Kind == kind && search.Matches(kind, x.Name)).ToArray();
                if (items.Length > 0) sections.Children.Add(CreateSection(kind, name, items));
            }
            if (sections.Children.Count == 0 || !search.IsFiltering && vm.Explorer.Items.All(x => x.Kind == ExplorerKind.MotionGraphics))
            {
                sections.Children.Add(new TextBlock
                {
                    Text = search.Text != "" ? "Nothing was found" : "Videos, sounds and pictures appear here after they were added in Files.",
                    FontSize = 12,
                    Foreground = Palette.DimText,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new(0, 8, 16, 0),
                });
            }
        }

        private StackPanel CreateSection(ExplorerKind kind, string name, IReadOnlyList<ExplorerItem> items)
        {
            // Without the space after the last one three of them fit into a row
            var list = new WrapPanel();
            foreach (var item in items)
            {
                var tile = new ExplorerTile(vm, timeline, item) { Margin = new(-2, 0, 6, 8), IsSelected = item == selected };
                tile.Pressed += pressed =>
                {
                    selected = pressed.Item;
                    foreach (var other in tiles) other.IsSelected = other == pressed;
                };
                tile.Refresh();
                tiles.Add(tile);
                list.Children.Add(tile);
            }

            var section = new StackPanel();
            var toggle = Palette.CreateButton("", null, () => { });
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.FontWeight = FontWeight.SemiBold;
            toggle.Padding = new(0, 2);
            void Update()
            {
                list.IsVisible = !closed.Contains(kind);
                toggle.Content = $"{(list.IsVisible ? "▾" : "▸")}  {name}";
            }
            toggle.Click += (_, _) =>
            {
                if (!closed.Remove(kind)) closed.Add(kind);
                Update();
            };
            Update();

            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(0, 0, 16, 0) };
            if (kind == ExplorerKind.MotionGraphics && vm.Explorer.HasScriptGraphics)
            {
                var script = Palette.CreateButton("Add from script", "Adds the graphics of all headings and pictures in the script one after the other, beginning at the playhead", vm.Clips.InsertScriptGraphics);
                script.Background = Palette.Item;
                script.FontSize = 11;
                right.Children.Add(script);
            }
            right.Children.Add(new TextBlock { Text = $"{items.Count}", FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center });
            section.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new(0, 4, 0, 4), Children = { toggle.Col(0), right.Col(1) } });
            section.Children.Add(list);
            return section;
        }
    }
}
