using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using System;
using System.Linq;

namespace Skmr.Editor.UI.Components.Explorer
{
    /// <summary>A picture with a name, which can be dragged</summary>
    internal class Tile : UserControl
    {
        private const double PictureWidth = 108;
        private const double PictureHeight = 61;
        private const double DragThreshold = 4;

        private readonly IExplorer explorer;
        private readonly Border frame;
        private readonly Image image = new() { Stretch = Stretch.UniformToFill };
        private readonly TextBlock length = new() { FontSize = 9, Foreground = Palette.Text };
        private readonly Border lengthBox;
        private readonly TextBlock name;
        private readonly Border mark = new() { Width = 8, Height = 8, CornerRadius = new(2), Margin = new(2, 0, 3, 0) };
        private Point? pressed;
        private IExplorerDrag? drag;
        private Control? ghost;

        public IExplorerItem Item { get; }
        public bool IsSelected { set => frame.BorderBrush = value ? Palette.Accent : Brushes.Transparent; }

        public Tile(IExplorer explorer, IExplorerItem item)
        {
            this.explorer = explorer;
            Item = item;
            lengthBox = new Border
            {
                Background = new SolidColorBrush(Colors.Black, 0.65),
                CornerRadius = new(2),
                Padding = new(3, 1),
                Margin = new(4),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = length,
            };
            frame = new Border
            {
                BorderThickness = new(2),
                CornerRadius = new(4),
                Child = new Panel
                {
                    Width = PictureWidth,
                    Height = PictureHeight,
                    Background = Palette.Item,
                    ClipToBounds = true,
                    Children = { image, lengthBox },
                },
            };
            name = new TextBlock { Text = item.Name, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(2, 0) };
            Background = Brushes.Transparent;
            Content = new StackPanel { Spacing = 2, Children = { frame, new DockPanel { Width = PictureWidth + 4, Children = { mark, name } } } };
            ContextMenu = CreateMenu(item);
            Update();
        }

        /// <returns>null without commands</returns>
        public static ContextMenu? CreateMenu(IExplorerItem item)
        {
            var commands = item.Commands;
            if (commands.Count == 0) return null;
            var menu = new ContextMenu();
            foreach (var command in commands)
            {
                var entry = new MenuItem { Header = command.Name };
                if (command.ToolTip is not null) ToolTip.SetTip(entry, command.ToolTip);
                entry.Click += (_, _) => command.Run();
                menu.Items.Add(entry);
            }
            return menu;
        }

        /// <summary>Shows what was loaded in the meantime.</summary>
        public void Update()
        {
            var details = Item.GetDetails();
            image.Source = details.Picture;
            length.Text = details.Length;
            lengthBox.IsVisible = details.Length is not null;
            mark.Background = details.Mark;
            mark.IsVisible = details.Mark is not null;
            name.Foreground = details.HasProblem ? Palette.Error : Palette.Text;
            ToolTip.SetTip(this, details.ToolTip ?? Item.Name);
        }

        #region Mouse

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            // Completes the input in a text box, and the keys do not belong to it anymore
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            e.Handled = true;
            var isLeft = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
            // The other buttons only select the item to which the menu belongs
            if (!isLeft && ContextMenu is null) return;
            if (explorer.IsSelected(Item)) explorer.SelectAgain(Item);
            else explorer.Select(Item);
            if (!isLeft) return;
            if (e.ClickCount == 2)
            {
                Item.Open();
                return;
            }
            pressed = e.GetPosition(this);
            e.Pointer.Capture(this);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (pressed is not Point start) return;
            var distance = e.GetPosition(this) - start;
            if (drag is null)
            {
                if (Math.Max(Math.Abs(distance.X), Math.Abs(distance.Y)) < DragThreshold) return;
                drag = Item.BeginDrag();
                if (drag is null) return;
                ShowGhost();
            }
            drag.Move(e);
            MoveGhost(e);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            var completed = drag;
            End();
            completed?.Drop(e);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            drag?.Cancel();
            End();
        }

        private void End()
        {
            pressed = null;
            drag = null;
            // The tile itself can already be removed
            if (ghost?.Parent is Panel layer) layer.Children.Remove(ghost);
            ghost = null;
        }

        private void ShowGhost()
        {
            if (AdornerLayer.GetAdornerLayer(this) is not AdornerLayer layer) return;
            ghost = new Border
            {
                Width = PictureWidth,
                Height = PictureHeight,
                Opacity = 0.7,
                IsHitTestVisible = false,
                Background = new VisualBrush(frame),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            layer.Children.Add(ghost);
        }

        private void MoveGhost(PointerEventArgs e)
        {
            if (ghost is null || ghost.Parent is not Visual layer) return;
            // Next to the mouse, so that the target stays visible
            var point = e.GetPosition(layer) + new Point(14, 14);
            Canvas.SetLeft(ghost, point.X);
            Canvas.SetTop(ghost, point.Y);
        }

        #endregion
    }
}
