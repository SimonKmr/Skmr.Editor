using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Element
{
    /// <summary>The curve between two keyframes, or of the fade between two clips, with buttons for the usual ones.</summary>
    internal class EasingEditor : StackPanel
    {
        private readonly TextBlock title;
        private readonly TextBlock hint = new() { FontSize = 11, Foreground = Palette.DimText, Margin = new(8, 0, 8, 6), TextWrapping = TextWrapping.Wrap };
        private readonly StackPanel presets = new() { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(8, 0, 8, 6) };
        private readonly List<(Easing Easing, Button Button)> buttons = [];
        private readonly CurveBox curve;

        /// <summary>Possibly many times during a single edit</summary>
        public event Action<Easing>? ValueChanged;

        /// <summary>The edit is finished</summary>
        public event Action? Completed;

        /// <param name="isFade">A fade can neither go beyond both clips nor jump, that would be a cut</param>
        public EasingEditor(string? name, bool isFade)
        {
            title = Palette.CreateTitle(name ?? "");
            title.IsVisible = name is not null;
            curve = new CurveBox
            {
                MinimumY = isFade ? 0 : Easing.MinimumY,
                MaximumY = isFade ? 1 : Easing.MaximumY,
                Height = isFade ? 110 : 230,
                Margin = new(8, 0, 8, 8),
            };
            curve.ValueChanged += () => ValueChanged?.Invoke(Easing.Create(curve.First.X, curve.First.Y, curve.Second.X, curve.Second.Y));
            curve.Completed += () => Completed?.Invoke();

            AddPreset(Easing.Linear, "Linear");
            AddPreset(Easing.EaseInOut, isFade ? "Easy ease" : "Easy ease (F9)");
            AddPreset(Easing.EaseIn, "Ease in, starts slowly");
            AddPreset(Easing.EaseOut, "Ease out, ends slowly");
            if (!isFade)
            {
                AddPreset(Easing.Overshoot, "Overshoot, goes a little too far and comes back");
                AddPreset(Easing.Hold, "Hold, jumps at the next keyframe");
            }
            Children.AddRange([title, hint, presets, curve]);
        }

        private void AddPreset(Easing easing, string toolTip)
        {
            var button = Palette.CreateButton("", toolTip, () =>
            {
                ValueChanged?.Invoke(easing);
                Completed?.Invoke();
            });
            button.Padding = new(5);
            button.Content = new Icon(easing) { Width = 24, Height = 18 };
            presets.Children.Add(button);
            buttons.Add((easing, button));
        }

        /// <param name="easing">null if there is nothing that can be changed, only the text is shown then</param>
        public void Show(string text, Easing? easing)
        {
            hint.Text = text;
            presets.IsVisible = curve.IsVisible = easing is not null;
            if (easing is null) return;
            curve.Show(new Point(easing.X1, easing.Y1), new Point(easing.X2, easing.Y2), easing.IsHold);
            foreach (var (preset, button) in buttons) button.Background = preset == easing ? Palette.Selected : Palette.Item;
        }

        private class Icon(Easing easing) : Control
        {
            public override void Render(DrawingContext context) => context.DrawGeometry(null, new Pen(Palette.Text, 1.5),
                CurveBox.CreateGeometry(new Rect(Bounds.Size).Deflate(new Thickness(1, 3)), new(easing.X1, easing.Y1), new(easing.X2, easing.Y2), easing.IsHold));
        }
    }
}
