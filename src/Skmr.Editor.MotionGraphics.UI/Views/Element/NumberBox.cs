using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Element
{
    /// <summary>
    /// A number that is changed by dragging it sideways, or by clicking on it and typing.
    /// The mouse cursor is hidden and stays where it is while dragging, so that the edge of the screen is no limit.
    /// </summary>
    internal class NumberBox : TextBox
    {
        private const double DragThreshold = 3;

        private static readonly Cursor dragCursor = new(StandardCursorType.SizeWestEast);
        private static readonly Cursor textCursor = new(StandardCursorType.Ibeam);

        private double value;
        private Point? pressed;
        private bool isDragging;

        /// <summary>Not rounded, so that slow movements are not lost</summary>
        private double draggedValue;

        /// <summary>Where the cursor is held, null when it moves freely</summary>
        private PixelPoint? heldCursor;
        private PixelPoint lastCursor;
        private double lastX;

        public double Minimum { get; init; } = double.MinValue;
        public double Maximum { get; init; } = double.MaxValue;
        public bool IsInteger { get; init; }

        /// <summary>Change per pixel while dragging</summary>
        public double Step { get; init; } = 1;

        /// <summary>The value changed, possibly many times during a single edit</summary>
        public event Action<double>? ValueChanged;

        /// <summary>The edit is finished</summary>
        public event Action? Completed;

        protected override Type StyleKeyOverride => typeof(TextBox);

        public double Value
        {
            get => value;
            set
            {
                this.value = value;
                if (!IsFocused) ShowValue();
            }
        }

        public NumberBox()
        {
            FontSize = 11;
            MinHeight = 0;
            MinWidth = 0;
            Height = 20;
            Padding = new(5, 1);
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center;
            Cursor = dragCursor;
            ShowValue();

            // Before the text box starts to select text
            AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
            AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        }

        protected override void OnLoaded(RoutedEventArgs e)
        {
            base.OnLoaded(e);

            // The template sets its own cursor for the text, which would hide the one of this control
            var content = this.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault();
            content?.Bind(CursorProperty, this.GetObservable(CursorProperty));
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsFocusedProperty) Cursor = IsFocused ? textCursor : dragCursor;
        }

        private void ShowValue() => Text = value.ToString(IsInteger ? "0" : "0.##", CultureInfo.InvariantCulture);

        private void Change(double newValue)
        {
            newValue = Math.Clamp(IsInteger ? Math.Round(newValue) : Math.Round(newValue, 3), Minimum, Maximum);
            if (newValue == value) return;
            value = newValue;
            ValueChanged?.Invoke(value);
        }

        private void OnPressed(object? sender, PointerPressedEventArgs e)
        {
            if (IsFocused || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            pressed = e.GetPosition(this);
            lastX = pressed.Value.X;
            heldCursor = e.Pointer.Type == PointerType.Mouse ? MouseCursor.Position : null;
            lastCursor = heldCursor ?? default;
            draggedValue = value;
            isDragging = false;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        private void OnMoved(object? sender, PointerEventArgs e)
        {
            if (pressed is not Point start) return;
            e.Handled = true;

            isDragging |= Math.Abs(e.GetPosition(this).X - start.X) >= DragThreshold;
            if (!isDragging) return;

            // A cursor that moves stays visible, otherwise it would appear somewhere else afterwards
            if (heldCursor is not null) MouseCursor.IsVisible = false;

            var distance = GetDistance(e) * Step * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1);
            draggedValue = Math.Clamp(draggedValue + distance, Minimum, Maximum);
            Change(draggedValue);
            ShowValue();
        }

        /// <returns>Horizontal movement since the last call</returns>
        private double GetDistance(PointerEventArgs e)
        {
            double distance;
            if (heldCursor is PixelPoint held && MouseCursor.Position is PixelPoint cursor)
            {
                // The position of the event can be older than the last time the cursor was moved back
                distance = (cursor.X - lastCursor.X) / (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
                if (cursor != held) MouseCursor.MoveTo(held);
                lastCursor = MouseCursor.Position ?? held;
                return distance;
            }

            var x = e.GetPosition(this).X;
            distance = x - lastX;
            lastX = x;
            return distance;
        }

        private void OnReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (pressed is null) return;
            pressed = null;
            MouseCursor.IsVisible = true;
            e.Pointer.Capture(null);
            e.Handled = true;

            if (isDragging)
            {
                Completed?.Invoke();
                return;
            }

            Focus();
            SelectAll();
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            if (pressed is null) return;
            pressed = null;
            MouseCursor.IsVisible = true;
            if (isDragging) Completed?.Invoke();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter:
                    Apply();
                    SelectAll();
                    e.Handled = true;
                    break;
                case Key.Escape:
                    ShowValue();
                    TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
                    e.Handled = true;
                    break;
                case Key.Up or Key.Down:
                    Apply();
                    var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
                    Change(value + (e.Key == Key.Up ? step : -step));
                    ShowValue();
                    Completed?.Invoke();
                    e.Handled = true;
                    break;
                default:
                    base.OnKeyDown(e);
                    break;
            }
        }

        protected override void OnLostFocus(RoutedEventArgs e)
        {
            base.OnLostFocus(e);
            Apply();
        }

        private void Apply()
        {
            // Both decimal separators are accepted
            if (double.TryParse(Text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
            {
                // The text is rounded, it does not replace the exact value when it was not edited
                var isEdited = Text != value.ToString(IsInteger ? "0" : "0.##", CultureInfo.InvariantCulture);
                if (isEdited) Change(number);
            }
            ShowValue();
            Completed?.Invoke();
        }
    }
}
