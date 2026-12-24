using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <param name="Icon">Lines in a square with a size of 20</param>
    internal record WorkspaceItem(Workspace Workspace, string Name, string Description, string Icon);

    /// <summary>The page on which the workspace of the project is chosen.</summary>
    internal class WorkspacesControl : UserControl
    {
        // New workspaces only have to be added here and to the enum
        private static readonly WorkspaceItem[] items =
        [
            new(Workspace.General, "General", "All tools, nothing prepared", "M2,2 H8 V8 H2 Z M12,2 H18 V8 H12 Z M2,12 H8 V18 H2 Z M12,12 H18 V18 H12 Z"),
            new(Workspace.Travel, "Travel", "Days and places become chapters", "M10,18 C5,12 4,10 4,7.5 A6,6 0 0 1 16,7.5 C16,10 15,12 10,18 Z M8,7.5 A2,2 0 1 1 12,7.5 A2,2 0 1 1 8,7.5 Z"),
            new(Workspace.VideoEssay, "Video essay", "Your text and voice lead the video", "M4,2 H16 V18 H4 Z M7,6 H13 M7,10 H13 M7,14 H11"),
            new(Workspace.Gaming, "Gaming", "Highlights out of long recordings", "M6,5 H14 C18,5 19,15 16.5,15 C15,15 14,12 13,12 H7 C6,12 5,15 3.5,15 C1,15 2,5 6,5 Z M7,7 V10 M5.5,8.5 H8.5 M13,8.5 H13.5"),
            new(Workspace.Tutorial, "Tutorial", "Step by step with screen recordings", "M2,3 H18 V14 H2 Z M7,18 H13 M10,14 V18 M6,8.5 L9,11 L14,6"),
            new(Workspace.MusicVideo, "Music video", "Cuts follow the beat", "M7,15 V4 L16,2 V13 M2,15 A2.5,2.5 0 1 1 7,15 A2.5,2.5 0 1 1 2,15 Z M11,13 A2.5,2.5 0 1 1 16,13 A2.5,2.5 0 1 1 11,13 Z"),
            new(Workspace.Podcast, "Podcast", "Several cameras, one conversation", "M7,5 A3,3 0 0 1 13,5 V10 A3,3 0 0 1 7,10 Z M4,9 V10 A6,6 0 0 0 16,10 V9 M10,16 V18 M7,18 H13"),
            new(Workspace.Short, "Short", "Vertical and under a minute", "M6,2 H14 V18 H6 Z M9,8 L12,10 L9,12 Z"),
            new(Workspace.Family, "Family", "Birthdays, holidays, everyday life", "M10,17 C4,12 2,10 2,7 A4,4 0 0 1 10,6 A4,4 0 0 1 18,7 C18,10 16,12 10,17 Z"),
        ];

        public WorkspacesControl(WorkspacesViewModel vm)
        {
            var updates = new List<Action>();
            var cards = new WrapPanel { Margin = new(16, 0) };
            foreach (var item in items) cards.Children.Add(CreateCard(vm, item, updates));

            Background = Palette.Background;
            Content = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new StackPanel
                {
                    Margin = new(0, 16),
                    Children =
                    {
                        new TextBlock { Text = "Workspaces", FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, Margin = new(24, 0) },
                        new TextBlock { Text = "What do you want to make? You can switch at any time, the content of the project stays the same.", FontSize = 12, Foreground = Palette.DimText, TextWrapping = TextWrapping.Wrap, Margin = new(24, 4, 24, 12) },
                        cards,
                    },
                },
            };

            void Update()
            {
                foreach (var update in updates) update();
            }
            vm.CurrentChanged += Update;
            Update();
        }

        private static Border CreateCard(WorkspacesViewModel vm, WorkspaceItem item, List<Action> updates)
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
                if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) vm.Select(item.Workspace);
            };

            updates.Add(() =>
            {
                current.IsVisible = vm.Current == item.Workspace;
                card.BorderBrush = current.IsVisible ? Palette.Accent : Brushes.Transparent;
            });
            return card;
        }
    }
}
