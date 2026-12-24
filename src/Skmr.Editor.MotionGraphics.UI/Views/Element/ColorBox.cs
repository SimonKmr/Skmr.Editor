using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using System;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Element
{
    /// <summary>Shows a color and edits it as #RRGGBB or #RRGGBBAA. A click on the color opens the separate numbers.</summary>
    internal class ColorBox : StackPanel
    {
        private readonly Border swatch;
        private readonly TextBox text;
        private readonly NumberBox[] channels;
        private double[] value = [0, 0, 0, 255];

        public event Action<double[]>? ValueChanged;
        public event Action? Completed;

        public double[] Value
        {
            get => value;
            set
            {
                this.value = value;
                swatch.Background = new SolidColorBrush(new Color((byte)value[3], (byte)value[0], (byte)value[1], (byte)value[2]));
                for (int i = 0; i < channels.Length; i++) channels[i].Value = value[i];
                if (!text.IsFocused) ShowValue();
            }
        }

        public ColorBox()
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal;
            Spacing = 3;

            swatch = new Border { Width = 20, Height = 20, BorderBrush = Palette.DimText, BorderThickness = new(1), CornerRadius = new(2), Cursor = new Cursor(StandardCursorType.Hand) };
            text = new TextBox
            {
                Width = 84,
                Height = 20,
                MinHeight = 0,
                FontSize = 11,
                Padding = new(5, 1),
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            text.LostFocus += (_, _) => Apply();
            text.KeyDown += OnKeyDown;

            string[] names = ["R", "G", "B", "A"];
            channels = names.Select(CreateChannel).ToArray();
            // Transient, because a focused number would select its text instead of being dragged
            var flyout = new Flyout { Content = CreateChannelPanel(names), ShowMode = FlyoutShowMode.Transient };
            swatch.PointerPressed += (_, e) =>
            {
                flyout.ShowAt(swatch);
                e.Handled = true;
            };

            Children.Add(swatch);
            Children.Add(text);
            Value = value;
        }

        private NumberBox CreateChannel(string name, int index)
        {
            var box = new NumberBox { Width = 60, Minimum = 0, Maximum = 255, IsInteger = true };
            box.ValueChanged += x =>
            {
                var color = value.ToArray();
                color[index] = x;
                Value = color;
                ValueChanged?.Invoke(color);
            };
            box.Completed += () => Completed?.Invoke();
            return box;
        }

        private StackPanel CreateChannelPanel(string[] names)
        {
            var panel = new StackPanel { Spacing = 4 };
            panel.Children.AddRange(names.Zip(channels, (name, box) => new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = name, Width = 10, FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                    box,
                },
            }));
            return panel;
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            Apply();
            text.SelectAll();
            e.Handled = true;
        }

        private void ShowValue() => text.Text = "#" + string.Concat(value.Select(x => ((byte)x).ToString("X2")));

        private void Apply()
        {
            if (TryParse(text.Text, out var color) && !color.SequenceEqual(value))
            {
                Value = color;
                ValueChanged?.Invoke(color);
            }
            ShowValue();
            Completed?.Invoke();
        }

        private static bool TryParse(string? text, out double[] color)
        {
            color = [];
            text = text?.Trim().TrimStart('#');
            if (text?.Length == 6) text += "FF";
            if (text?.Length != 8 || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number)) return false;

            color = [number >> 24, number >> 16 & 0xFF, number >> 8 & 0xFF, number & 0xFF];
            return true;
        }
    }
}
