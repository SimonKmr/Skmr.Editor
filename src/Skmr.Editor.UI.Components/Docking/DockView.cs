using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.UI.Components.Docking
{
    /// <summary>
    /// Shows panels in the arrangement of a <see cref="DockLayout"/>. They have tabs, with which they can be dragged to another place, closed or added again.
    /// It also decides which panel gets a key: the one that was clicked last, or the one with key priority if that does not use it.
    /// </summary>
    public sealed class DockView : UserControl
    {
        private const double RowGap = 4, ColumnGap = 1, SplitterSize = 7;
        // More than there are areas normally. Layouts that were replaced by others are not needed anymore
        private const int MaximumTrees = 8;
        // A panel is placed next to another one if it is dropped this close to its border
        private const double SideShare = 0.25;

        private readonly Dictionary<string, DockItem> items;
        // The one of the current layout is the last one
        private readonly List<Tree> trees = [];
        private readonly Panel area = new();
        // They stay part of the window, so that nothing has to be created again
        private readonly Panel parking = new() { IsVisible = false };
        private readonly Canvas overlay = new() { IsHitTestVisible = false };
        private readonly Border zone = new() { Background = Palette.Graph, BorderBrush = Palette.Accent, BorderThickness = new(2), IsVisible = false };
        private readonly TextBlock dragName = new() { FontSize = 12, Foreground = Palette.Text };
        private readonly Border dragLabel;

        private Tree current;
        private DockItem? dragged;
        private Key? heldKey;
        private TopLevel? window;
        private (DockGroup Group, DockSide Side, int? Index)? target;

        public DockLayout Layout { get; private set; }

        /// <summary>What can be added to the current layout</summary>
        public IReadOnlyList<DockChoice> Choices { get; private set; } = [];

        /// <summary>Without tabs the panels can not be changed</summary>
        public bool HasTabs { get; private set; }

        /// <summary>The visible panel that was clicked last, null for none</summary>
        public string? Active { get; private set; }

        public bool IsDragging => dragged is not null;

        /// <param name="items">If no visible panel has key priority, the first one of them that is visible gets the keys</param>
        public DockView(IEnumerable<DockItem> items, DockLayout layout)
        {
            this.items = items.ToDictionary(x => x.Id);
            Layout = layout;
            current = GetTree(layout);
            dragLabel = new Border
            {
                Background = Palette.Popup,
                BorderBrush = Palette.Accent,
                BorderThickness = new(1),
                CornerRadius = new(4),
                Padding = new(12, 6),
                IsVisible = false,
                Child = dragName,
            };
            Background = Palette.Border;
            Focusable = false;
            overlay.Children.AddRange([zone, dragLabel]);
            parking.Children.AddRange(this.items.Values.Select(x => x.Content));
            Content = new Panel { Children = { area, parking, overlay } };
            AttachedToVisualTree += (_, _) =>
            {
                window = TopLevel.GetTopLevel(this)!;
                window.AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
                window.AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
                if (window is Window x) x.Deactivated += OnWindowDeactivated;
            };
            DetachedFromVisualTree += (_, _) =>
            {
                heldKey = null;
                window?.RemoveHandler(KeyDownEvent, OnWindowKeyDown);
                window?.RemoveHandler(KeyUpEvent, OnWindowKeyUp);
                if (window is Window x) x.Deactivated -= OnWindowDeactivated;
                window = null;
            };
        }

        public void Show(DockLayout layout, bool hasTabs, IReadOnlyList<DockChoice> choices)
        {
            CancelDrag();
            Layout.Changed -= Update;
            if (Layout != layout) Active = null;
            (Layout, HasTabs, Choices) = (layout, hasTabs, choices);
            current = GetTree(layout);
            foreach (var tree in trees) tree.View.IsVisible = tree == current;
            Layout.Changed += Update;
            Update();
        }

        private Tree GetTree(DockLayout layout)
        {
            var tree = trees.Find(x => x.Layout == layout) ?? new Tree(layout);
            if (trees.Remove(tree)) trees.Add(tree);
            else
            {
                trees.Add(tree);
                area.Children.Add(tree.View);
            }
            if (trees.Count > MaximumTrees)
            {
                foreach (var group in trees[0].Groups.Values) group.Clear();
                area.Children.Remove(trees[0].View);
                trees.RemoveAt(0);
            }
            return tree;
        }

        internal DockItem? GetItem(string id) => items.GetValueOrDefault(id);

        internal void Park(Control content)
        {
            (content.Parent as Panel)?.Children.Remove(content);
            parking.Children.Add(content);
        }

        /// <summary>Hiding a text box does not complete its input.</summary>
        internal void CompleteInput() => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

        #region Layout

        private void Update()
        {
            var parts = GetParts(Layout.Root).ToList();
            var groups = current.Groups;
            if (!parts.SequenceEqual(current.Parts))
            {
                // The contents have to leave the old groups before they can get a new place
                foreach (var old in groups.Where(x => !parts.Contains(x.Key)).ToArray())
                {
                    old.Value.Clear();
                    groups.Remove(old.Key);
                }
                foreach (var grid in current.Grids) grid.Children.Clear();
                foreach (var view in groups.Values) (view.Parent as Panel)?.Children.Remove(view);
                current.Grids.Clear();
                current.Limits.Clear();
                current.View.Children.Clear();
                current.View.Children.Add(Create(Layout.Root));
                current.Parts = parts;
            }
            if (Active is not null && !Layout.VisiblePanels.Contains(Active)) Active = null;
            foreach (var view in groups.Values) view.Update();
            foreach (var limit in current.Limits) limit();
            InvalidateMeasure();
        }

        // The end of a split has to be known, too
        private static IEnumerable<object> GetParts(DockNode node) => node is DockSplit split ? [split, .. split.Children.SelectMany(GetParts), split.IsVertical] : [node];

        private Control Create(DockNode node)
        {
            if (node is DockSplit split) return CreateGrid(split);
            var group = (DockGroup)node;
            if (!current.Groups.TryGetValue(group, out var view)) current.Groups.Add(group, view = new DockGroupView(this, group));
            return view;
        }

        private Grid CreateGrid(DockSplit split)
        {
            var grid = new Grid();
            var definitions = new List<DefinitionBase>();
            for (int i = 0; i < split.Children.Count; i++)
            {
                if (i > 0)
                {
                    var gap = new GridLength(split.IsVertical ? RowGap : ColumnGap);
                    if (split.IsVertical) grid.RowDefinitions.Add(new RowDefinition(gap));
                    else grid.ColumnDefinitions.Add(new ColumnDefinition(gap));
                    grid.Children.Add(CreateSplitter(split, definitions, i * 2 - 1));
                }
                var length = GetLength(split.Children[i]);
                var child = Create(split.Children[i]);
                if (split.IsVertical)
                {
                    var row = new RowDefinition(length);
                    grid.RowDefinitions.Add(row);
                    definitions.Add(row);
                    child.Row(i * 2);
                }
                else
                {
                    var column = new ColumnDefinition(length);
                    grid.ColumnDefinitions.Add(column);
                    definitions.Add(column);
                    child.Col(i * 2);
                }
                // Below the splitters
                grid.Children.Insert(i, child);
            }
            var tree = current;
            void Limit()
            {
                if (tree == current) LimitSizes(split, definitions, split.IsVertical ? grid.Bounds.Height : grid.Bounds.Width);
            }
            grid.SizeChanged += (_, _) => Limit();
            tree.Grids.Add(grid);
            tree.Limits.Add(Limit);
            return grid;
        }

        private static GridLength GetLength(DockNode node) => new(node.Size.Value, node.Size.IsShare ? GridUnitType.Star : GridUnitType.Pixel);

        private GridSplitter CreateSplitter(DockSplit split, List<DefinitionBase> definitions, int index)
        {
            // Wider than the line that is visible, which would be hard to hit
            var gap = split.IsVertical ? RowGap : ColumnGap;
            var margin = (gap - SplitterSize) / 2;
            var result = new GridSplitter
            {
                Background = Brushes.Transparent,
                Focusable = false,
                ResizeDirection = split.IsVertical ? GridResizeDirection.Rows : GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                MinWidth = 0,
                MinHeight = 0,
                Margin = split.IsVertical ? new(0, margin) : new(margin, 0),
            };
            if (split.IsVertical) result.Row(index);
            else result.Col(index);
            result.DragCompleted += (_, _) => Layout.SetSizes(split, [.. definitions.Select(GetSize)]);
            return result;

            DockSize GetSize(DefinitionBase definition)
            {
                var (length, actual) = definition is RowDefinition row ? (row.Height, row.ActualHeight) : (((ColumnDefinition)definition).Width, ((ColumnDefinition)definition).ActualWidth);
                // In a small window there can be less than what is set
                return new(Math.Max(length.IsStar ? length.Value : Math.Min(length.Value, actual), 0.001), length.IsStar);
            }
        }

        /// <summary>In small windows parts with a fixed size become smaller before the others disappear.</summary>
        private void LimitSizes(DockSplit split, List<DefinitionBase> definitions, double available)
        {
            // Not visible yet
            if (available <= 0) return;
            var minimums = split.Children.Select(x => GetMinimum(x, split.IsVertical)).ToArray();
            available -= (split.Children.Count - 1) * (split.IsVertical ? RowGap : ColumnGap);
            // Then everything has to become smaller
            var scale = Math.Min(1, available / Math.Max(1, minimums.Sum()));
            for (int i = 0; i < minimums.Length; i++) minimums[i] = Math.Max(0, minimums[i] * scale);

            // What the parts with a fixed size want in addition to their minimum, and what is there for it
            var wanted = split.Children.Select((x, i) => x.Size.IsShare ? 0 : Math.Max(0, x.Size.Value - minimums[i])).ToArray();
            var room = Math.Max(0, available - minimums.Sum());
            for (int i = 0; i < definitions.Count; i++)
            {
                var maximum = minimums[i] + (wanted.Sum() > room && wanted[i] > 0 ? wanted[i] * room / wanted.Sum() : room);
                var length = GetLength(split.Children[i]);
                if (definitions[i] is RowDefinition row) (row.Height, row.MinHeight, row.MaxHeight) = (length, minimums[i], maximum);
                else if (definitions[i] is ColumnDefinition column) (column.Width, column.MinWidth, column.MaxWidth) = (length, minimums[i], maximum);
            }
        }

        private double GetMinimum(DockNode node, bool isVertical)
        {
            if (node is DockGroup group) return isVertical ? current.Groups[group].MinimumSize.Height : current.Groups[group].MinimumSize.Width;
            var split = (DockSplit)node;
            var minimums = split.Children.Select(x => GetMinimum(x, isVertical));
            return split.IsVertical == isVertical ? minimums.Sum() + (split.Children.Count - 1) * (isVertical ? RowGap : ColumnGap) : minimums.Max();
        }

        #endregion

        #region Keys

        /// <summary>The panel with key priority, or the first one with keys if that is not visible</summary>
        public string? KeyPanel
        {
            get
            {
                var visible = Layout.VisiblePanels.ToHashSet();
                return Layout.KeyPriority is { } priority && visible.Contains(priority) ? priority : items.Values.FirstOrDefault(x => x.GetCommand is not null && visible.Contains(x.Id))?.Id;
            }
        }

        /// <param name="panel">null for none</param>
        public void Activate(string? panel)
        {
            if (Active == panel || !HasTabs) return;
            Active = panel;
            foreach (var view in current.Groups.Values) view.UpdateKeys();
        }

        /// <returns>null if no panel uses the key</returns>
        public Action? GetCommand(KeyEventArgs e)
        {
            if (e.Key == heldKey) return () => { };
            var keyPanel = KeyPanel;
            return (Active is null ? null : GetCommand(items[Active], e)) ?? (keyPanel is null || keyPanel == Active ? null : GetCommand(items[keyPanel], e));
        }

        private Action? GetCommand(DockItem item, KeyEventArgs e)
        {
            var result = item.GetCommand?.Invoke(e);
            if (result is not null && item.SingleKeys.Contains(e.Key)) heldKey = e.Key;
            return result;
        }

        // The command can move the focus to a text box, which must not get the repetitions either
        private void OnWindowKeyDown(object? sender, KeyEventArgs e) => e.Handled |= e.Key == heldKey;

        private void OnWindowKeyUp(object? sender, KeyEventArgs e)
        {
            if (e.Key == heldKey) heldKey = null;
        }

        // It is released in another window
        private void OnWindowDeactivated(object? sender, EventArgs e) => heldKey = null;

        /// <summary>Cancels dragging, otherwise no panel is active anymore.</summary>
        /// <returns>true if something was dragged</returns>
        public bool Escape()
        {
            if (IsDragging)
            {
                CancelDrag();
                return true;
            }
            Activate(null);
            return false;
        }

        #endregion

        /// <summary>
        /// The controls for a layout. They are kept while another one is shown, because it takes long to add many controls to the window.
        /// Only panels that are also used by the other layout have to move.
        /// </summary>
        private sealed class Tree(DockLayout layout)
        {
            public DockLayout Layout => layout;
            public Panel View { get; } = new();
            public Dictionary<DockGroup, DockGroupView> Groups { get; } = [];
            public List<Grid> Grids { get; } = [];
            public List<Action> Limits { get; } = [];

            /// <summary>The parts of the layout. If they are still the same, only the tabs have to change</summary>
            public List<object> Parts { get; set; } = [];
        }

        #region Drag

        internal void StartDrag(DockItem item)
        {
            if (!HasTabs) return;
            dragged = item;
            dragName.Text = item.Name;
        }

        internal void Drag(Point position)
        {
            if (dragged is null) return;
            target = null;
            zone.IsVisible = false;
            dragLabel.IsVisible = true;
            Canvas.SetLeft(dragLabel, position.X + 12);
            Canvas.SetTop(dragLabel, position.Y + 14);

            foreach (var (group, view) in current.Groups)
            {
                if (view.TranslatePoint(default, this) is not { } origin) continue;
                var bounds = new Rect(origin, view.Bounds.Size);
                if (!bounds.Contains(position)) continue;
                var inner = position - origin;
                if (view.GetTabIndex(inner) is { } tab)
                {
                    target = (group, DockSide.Center, tab.Index);
                    ShowZone(new Rect(origin.X + tab.X, origin.Y, 3, 28));
                    return;
                }
                var side = GetSide(inner.X / bounds.Width, inner.Y / bounds.Height);
                // It would stay where it is
                if (group.Panels.Contains(dragged.Id) && (side == DockSide.Center || group.Panels.Count == 1)) return;
                target = (group, side, null);
                ShowZone(side switch
                {
                    DockSide.Left => bounds.WithWidth(bounds.Width / 2),
                    DockSide.Right => new Rect(bounds.Center.X, bounds.Y, bounds.Width / 2, bounds.Height),
                    DockSide.Top => bounds.WithHeight(bounds.Height / 2),
                    DockSide.Bottom => new Rect(bounds.X, bounds.Center.Y, bounds.Width, bounds.Height / 2),
                    _ => bounds,
                });
                return;
            }
        }

        private static DockSide GetSide(double x, double y)
        {
            var (side, distance) = new[] { (DockSide.Left, x), (DockSide.Right, 1 - x), (DockSide.Top, y), (DockSide.Bottom, 1 - y) }.MinBy(x => x.Item2);
            return distance < SideShare ? side : DockSide.Center;
        }

        private void ShowZone(Rect bounds)
        {
            Canvas.SetLeft(zone, bounds.X);
            Canvas.SetTop(zone, bounds.Y);
            (zone.Width, zone.Height, zone.IsVisible) = (bounds.Width, bounds.Height, true);
        }

        internal void Drop()
        {
            var (item, place) = (dragged, target);
            CancelDrag();
            if (item is null || place is not { } x) return;
            Layout.Move(item.Id, x.Group, x.Side, x.Index);
            Activate(item.Id);
        }

        internal void CancelDrag()
        {
            (dragged, target) = (null, null);
            zone.IsVisible = dragLabel.IsVisible = false;
        }

        #endregion
    }
}
