using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.UI.Components.Navigation
{
    /// <param name="Icon">Lines in a square with a size of 20</param>
    public record CardItem<T>(T Value, string Name, string Description, string Icon);

    /// <summary>A whole page on which one of several things is chosen, such as the workspace of a project.</summary>
    public class CardPage<T> : UserControl where T : struct
    {
        private readonly List<Action<T?>> updates = [];

        /// <param name="choose">Also called for the card that is already the current one</param>
        public CardPage(string title, string description, IReadOnlyList<CardItem<T>> items, Action<T> choose)
        {
            var cards = new WrapPanel { Margin = new(16, 0) };
            foreach (var item in items) cards.Children.Add(CreateCard(item, choose));

            Background = Palette.Background;
            Content = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new StackPanel
                {
                    Margin = new(0, 16),
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, Margin = new(24, 0) },
                        new TextBlock { Text = description, FontSize = 12, Foreground = Palette.DimText, TextWrapping = TextWrapping.Wrap, Margin = new(24, 4, 24, 12) },
                        cards,
                    },
                },
            };
            Show(null);
        }

        /// <summary>Marks the card that is the current one.</summary>
        /// <param name="current">null for none of them</param>
        public void Show(T? current)
        {
            foreach (var update in updates) update(current);
        }

        private Border CreateCard(CardItem<T> item, Action<T> choose)
        {
            var icon = new Viewbox
            {
                Height = 44,
                Child = new Path { Data = Geometry.Parse("M0,0 M20,20 " + item.Icon), Width = 20, Height = 20, Stroke = Palette.Accent, StrokeThickness = 1 },
            };
            var current = new TextBlock { Text = "Current", FontSize = 11, Foreground = Palette.Accent, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(current, Dock.Right);

            var card = new Border
            {
                Width = 260,
                Margin = new(8),
                Background = Palette.Item,
                BorderThickness = new(2),
                CornerRadius = new(4),
                ClipToBounds = true,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel
                {
                    Children =
                    {
                        new Border { Height = 100, Background = Palette.Track, Child = icon },
                        new StackPanel
                        {
                            Spacing = 4,
                            Margin = new(12, 10),
                            Children =
                            {
                                new DockPanel { Children = { current, new TextBlock { Text = item.Name, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text } } },
                                new TextBlock { Text = item.Description, FontSize = 12, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis },
                            },
                        },
                    },
                },
            };
            card.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) choose(item.Value);
            };

            updates.Add(value =>
            {
                current.IsVisible = Equals(value, item.Value);
                card.BorderBrush = current.IsVisible ? Palette.Accent : Brushes.Transparent;
            });
            return card;
        }
    }
}
