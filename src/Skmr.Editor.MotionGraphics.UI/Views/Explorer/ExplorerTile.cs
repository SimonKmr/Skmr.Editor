using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Sound;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views.Explorer
{
    /// <summary>A picture with a name, which can be dragged to the timeline</summary>
    internal class ExplorerTile : UserControl
    {
        public const double PictureWidth = 108;
        private const double PictureHeight = 61;
        private const double DragThreshold = 4;

        private readonly MainViewModel vm;
        private readonly ClipTimelineControl timeline;
        private readonly Border frame;
        private readonly Image image = new() { Stretch = Stretch.UniformToFill };
        private readonly WaveformPicture waveform = new();
        private readonly TextBlock duration = new() { FontSize = 9, Foreground = Palette.Text };
        private readonly Border durationBox;
        private readonly TextBlock name;
        private Point? pressed;
        private ITimelineDrag? drag;
        private Control? ghost;

        public ExplorerItem Item { get; }

        /// <summary>The tile was clicked</summary>
        public event Action<ExplorerTile>? Pressed;

        public ExplorerTile(MainViewModel vm, ClipTimelineControl timeline, ExplorerItem item)
        {
            this.vm = vm;
            this.timeline = timeline;
            Item = item;

            durationBox = new Border
            {
                Background = new SolidColorBrush(Colors.Black, 0.65),
                CornerRadius = new(2),
                Padding = new(3, 1),
                Margin = new(4),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = duration,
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
                    Children = { image, waveform, durationBox },
                },
            };
            name = new TextBlock { Text = item.Name, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Width = PictureWidth, Margin = new(2, 0) };
            Background = Brushes.Transparent;
            Content = new StackPanel { Spacing = 2, Children = { frame, name } };
            if (item.Kind == ExplorerKind.MotionGraphics)
            {
                var edit = new MenuItem { Header = "Edit in Motion Graphics" };
                edit.Click += (_, _) =>
                {
                    if (vm.Document.Project.FindTemplate(item.Source) is { } graphic) vm.EditTemplate(graphic, null);
                };
                ContextMenu = new ContextMenu { Items = { CreateAddItem(), edit } };
            }
            else ContextMenu = new ContextMenu { Items = { CreateAddItem() } };
            IsSelected = false;
        }

        private MenuItem CreateAddItem()
        {
            var item = new MenuItem { Header = "Add at playhead" };
            item.Click += (_, _) => Add();
            return item;
        }

        public bool IsSelected { set => frame.BorderBrush = value ? Palette.Accent : Brushes.Transparent; }

        /// <summary>Shows what was loaded in the meantime.</summary>
        public void Refresh()
        {
            var file = vm.Explorer.GetFile(Item);
            image.Source = vm.Explorer.GetPicture(Item);
            waveform.IsVisible = Item.Kind == ExplorerKind.Audio;
            waveform.Show(file?.Waveform);
            var time = vm.Explorer.GetDuration(Item);
            durationBox.IsVisible = time is not null;
            if (time is TimeSpan t) duration.Text = $"{(int)Math.Round(t.TotalSeconds) / 60}:{(int)Math.Round(t.TotalSeconds) % 60:00}";
            name.Foreground = file?.Error is not null ? Palette.Error : Palette.Text;
            ToolTip.SetTip(this, file?.Error is string error ? $"{Item.Name}: {error}" : $"{Item.Name}\nDrag it to a track, or double click to add it at the playhead");
        }

        private Models.Layer? CreateClip() => Item.Kind != ExplorerKind.MotionGraphics ? vm.Clips.Create(Item.Source)
            : vm.Document.Project.FindTemplate(Item.Source) is { } graphic ? vm.Clips.Create(graphic) : null;

        private void Add()
        {
            if (CreateClip() is { } clip) vm.Clips.InsertAtPlayhead(clip);
        }

        #region Mouse

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            // Completes the input in a text box, and the keys belong to the timeline again
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            Pressed?.Invoke(this);
            e.Handled = true;
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                Add();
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
                if (Math.Max(Math.Abs(distance.X), Math.Abs(distance.Y)) < DragThreshold || CreateClip() is not { } clip) return;
                drag = timeline.CreateDrag(clip);
                ShowGhost();
            }
            timeline.Drag(drag, e);
            MoveGhost(e);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            var completed = drag;
            End();
            if (completed is not null) timeline.Drop(completed, e);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            if (drag is not null) timeline.CancelDrag();
            End();
        }

        private void End()
        {
            pressed = null;
            drag = null;
            if (ghost is not null) AdornerLayer.GetAdornerLayer(this)?.Children.Remove(ghost);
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
            // Next to the mouse, so that the clip in the timeline stays visible
            var point = e.GetPosition(layer) + new Point(14, 14);
            Canvas.SetLeft(ghost, point.X);
            Canvas.SetTop(ghost, point.Y);
        }

        #endregion

        /// <summary>The whole sound in a small picture</summary>
        private class WaveformPicture : Control
        {
            private Waveform? waveform;

            public void Show(Waveform? value)
            {
                waveform = value;
                InvalidateVisual();
            }

            public override void Render(DrawingContext context)
            {
                if (waveform is null) return;
                var middle = Bounds.Height / 2;
                for (double x = 4; x < Bounds.Width - 4; x += 3)
                {
                    int GetPart(double position) => (int)((position - 4) / (Bounds.Width - 8) * waveform.Length);
                    var (low, high) = waveform.GetRange(GetPart(x), Math.Max(GetPart(x) + 1, GetPart(x + 3)));
                    var height = Math.Max(1, Math.Min(1, Math.Max(-low, high)) * (middle - 8));
                    context.FillRectangle(Palette.SoundAccent, new Rect(x, middle - height, 2, height * 2));
                }
            }
        }
    }
}
