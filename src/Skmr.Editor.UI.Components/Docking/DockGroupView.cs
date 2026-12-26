using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.VisualTree;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.UI.Components.Docking
{
    /// <summary>The tabs of a <see cref="DockGroup"/> and the content of the selected one</summary>
    internal sealed class DockGroupView : Panel
    {
        private const double TabHeight = 28;

        private readonly DockView dock;
        private readonly WrapPanel strip = new() { Background = Palette.Background };
        private readonly Panel content = new() { ClipToBounds = true };
        private readonly List<Tab> tabs = [];

        public DockGroup Group { get; }

        public DockGroupView(DockView dock, DockGroup group)
        {
            (this.dock, Group) = (dock, group);
            Background = Palette.Background;
            Children.Add(new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { strip.Row(0), content.Row(1) } });

            // Also if the content uses the click
            AddHandler(PointerPressedEvent, (_, e) =>
            {
                // Text that was entered in another panel would still get the keys
                if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused && !this.IsVisualAncestorOf(focused)) dock.CompleteInput();
                dock.Activate(Group.Selected);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            strip.PointerPressed += (_, e) =>
            {
                dock.CompleteInput();
                dock.Activate(null);
                e.Handled = true;
            };
        }

        public Size MinimumSize
        {
            get
            {
                var size = dock.GetItem(Group.Selected)?.MinimumSize ?? default;
                return strip.IsVisible ? size.WithHeight(size.Height + TabHeight) : size;
            }
        }

        public void Update()
        {
            strip.IsVisible = dock.HasTabs;
            if (!tabs.Select(x => x.Item.Id).SequenceEqual(Group.Panels))
            {
                tabs.Clear();
                strip.Children.Clear();
                foreach (var item in Group.Panels.Select(dock.GetItem).OfType<DockItem>()) tabs.Add(new Tab(dock, item));
                strip.Children.AddRange(tabs);
                strip.Children.Add(CreateAddButton());
            }
            foreach (var tab in tabs) tab.Update(tab.Item.Id == Group.Selected);

            var selected = dock.GetItem(Group.Selected)?.Content;
            foreach (var old in content.Children.Where(x => x != selected).ToArray()) dock.Park(old);
            if (selected is not null && selected.Parent != content)
            {
                (selected.Parent as Panel)?.Children.Remove(selected);
                content.Children.Add(selected);
            }
            UpdateKeys();
        }

        /// <summary>Which panel is active or gets the keys has changed.</summary>
        public void UpdateKeys()
        {
            foreach (var tab in tabs) tab.UpdateKeys();
        }

        /// <summary>The contents are needed at another place.</summary>
        public void Clear()
        {
            foreach (var old in content.Children.ToArray()) dock.Park(old);
        }

        /// <returns>The place between the tabs, null if the position is not on them</returns>
        public (int Index, double X)? GetTabIndex(Point position)
        {
            if (!strip.IsVisible || position.Y > strip.Bounds.Height) return null;
            for (int i = 0; i < tabs.Count; i++)
            {
                var bounds = tabs[i].Bounds;
                if (position.Y < bounds.Bottom && position.X < bounds.Center.X) return (i, bounds.X);
            }
            return (tabs.Count, tabs.Count == 0 ? 0 : tabs[^1].Bounds.Right);
        }

        private Button CreateAddButton()
        {
            var button = Palette.CreateButton("", "Add a panel, or move it here", () => { }, "M10,4 V16 M4,10 H16");
            button.Height = TabHeight - 4;
            button.Margin = new(2, 0);
            var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            // It would open twice with Flyout
            button.Click += (_, _) =>
            {
                menu.Items.Clear();
                foreach (var isOwn in new[] { true, false })
                {
                    var choices = dock.Choices.Where(x => x.Origin is null == isOwn).ToArray();
                    if (choices.Length == 0) continue;
                    if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                    menu.Items.Add(new MenuItem { Header = isOwn ? "Panels of this area" : "From other areas", IsEnabled = false, FontSize = 11 });
                    foreach (var choice in choices) menu.Items.Add(CreateChoice(choice));
                }
                menu.ShowAt(button);
            };
            return button;
        }

        private MenuItem CreateChoice(DockChoice choice)
        {
            var details = choice.Origin ?? (dock.Layout.Find(choice.Id) is null ? "" : "✓");
            var item = new MenuItem
            {
                FontSize = 12,
                Header = new Grid
                {
                    MinWidth = 190,
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children =
                    {
                        new TextBlock { Text = dock.GetItem(choice.Id)!.Name }.Col(0),
                        new TextBlock { Text = details + (choice.Origin is not null && dock.Layout.Find(choice.Id) is not null ? "  ✓" : ""), Foreground = Palette.DimText }.Col(1),
                    },
                },
            };
            item.Click += (_, _) =>
            {
                dock.CompleteInput();
                dock.Layout.Move(choice.Id, Group);
                dock.Activate(choice.Id);
            };
            return item;
        }

        /// <summary>Selects its panel, and can be dragged to another place</summary>
        private sealed class Tab : Border
        {
            private const double DragDistance = 6;

            private readonly DockView dock;
            private readonly TextBlock text;
            private readonly Button close;
            // Its place is always reserved, so that the tabs do not move with every click
            private readonly Ellipse keys = new() { Width = 8, Height = 8, Stroke = Palette.Accent, StrokeThickness = 1.5, Margin = new(0, 1, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            private Point? pressed;
            private bool isDragged;

            public DockItem Item { get; }

            public Tab(DockView dock, DockItem item)
            {
                (this.dock, Item) = (dock, item);
                text = new TextBlock { Text = item.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                close = Palette.CreateButton("", "Close", Close, "M6,6 L14,14 M14,6 L6,14");
                close.Padding = new(1);
                close.MinWidth = 0;
                close.Foreground = Palette.DimText;

                Height = TabHeight;
                Padding = new(4, 0);
                Background = Brushes.Transparent;
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { keys, text, new Border { Width = 22, Child = close } } };

                var priority = new MenuItem { Header = "Has key priority", FontSize = 12, ToggleType = MenuItemToggleType.CheckBox };
                priority.Click += (_, _) => dock.Layout.SetKeyPriority(dock.Layout.KeyPriority == item.Id ? null : item.Id);
                var closeItem = new MenuItem { Header = "Close", FontSize = 12 };
                closeItem.Click += (_, _) => Close();
                var menu = new ContextMenu { Items = { priority, new Separator(), closeItem } };
                menu.Opening += (_, _) =>
                {
                    priority.IsChecked = dock.KeyPanel == item.Id;
                    priority.IsEnabled = item.GetCommand is not null;
                    closeItem.IsEnabled = dock.Layout.CanClose(item.Id);
                };
                ContextMenu = menu;
            }

            public void Update(bool isSelected)
            {
                text.Foreground = isSelected ? Palette.Text : Palette.DimText;
                text.FontWeight = isSelected ? FontWeight.Medium : FontWeight.Normal;
                close.IsVisible = isSelected && dock.Layout.CanClose(Item.Id);
                UpdateKeys();
            }

            /// <summary>A filled circle for the panel that was clicked, an empty one for the panel with key priority</summary>
            public void UpdateKeys()
            {
                var isActive = dock.Active == Item.Id;
                var isShown = isActive || dock.KeyPanel == Item.Id;
                keys.Fill = isActive ? Palette.Accent : Brushes.Transparent;
                keys.Opacity = isShown ? 1 : 0;
                ToolTip.SetTip(keys, !isShown ? null : isActive ? "Clicked last, gets the keys that it uses first" : "Gets the keys that the clicked panel does not use");
            }

            private void Close()
            {
                dock.CompleteInput();
                dock.Layout.Close(Item.Id);
            }

            protected override void OnPointerPressed(PointerPressedEventArgs e)
            {
                base.OnPointerPressed(e);
                if (e.Handled) return;
                e.Handled = true;
                var properties = e.GetCurrentPoint(this).Properties;
                if (properties.IsMiddleButtonPressed)
                {
                    Close();
                    return;
                }
                dock.CompleteInput();
                dock.Layout.Select(Item.Id);
                dock.Activate(Item.Id);
                if (!properties.IsLeftButtonPressed) return;
                (pressed, isDragged) = (e.GetPosition(dock), false);
                e.Pointer.Capture(this);
            }

            protected override void OnPointerMoved(PointerEventArgs e)
            {
                base.OnPointerMoved(e);
                if (pressed is not { } start) return;
                var position = e.GetPosition(dock);
                if (!isDragged && Math.Max(Math.Abs(position.X - start.X), Math.Abs(position.Y - start.Y)) >= DragDistance)
                {
                    // Only once, it can be cancelled while the button is still pressed
                    isDragged = true;
                    dock.StartDrag(Item);
                }
                dock.Drag(position);
            }

            protected override void OnPointerReleased(PointerReleasedEventArgs e)
            {
                base.OnPointerReleased(e);
                if (e.InitialPressMouseButton != MouseButton.Left || pressed is null) return;
                pressed = null;
                e.Pointer.Capture(null);
                e.Handled = true;
                dock.Drop();
            }

            protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
            {
                base.OnPointerCaptureLost(e);
                if (pressed is null) return;
                pressed = null;
                dock.CancelDrag();
            }
        }
    }
}
