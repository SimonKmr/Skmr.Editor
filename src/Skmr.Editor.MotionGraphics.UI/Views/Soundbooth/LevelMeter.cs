using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Soundbooth
{
    /// <summary>How loud the microphone is at the moment. It is empty while nothing is recorded.</summary>
    internal class LevelMeter : Control
    {
        private const double Minimum = -60;

        // Closer to the maximum the recording can become distorted
        private const double High = -12;
        private const double TooHigh = -3;

        // Peaks have to be visible for a moment
        private const int ShownParts = 15;
        private const double BarWidth = 150;

        private readonly SoundboothViewModel vm;
        private double? volume;

        public LevelMeter(SoundboothViewModel vm)
        {
            this.vm = vm;
            Width = BarWidth + 60;
            Height = 16;
            vm.Progressed += Update;
            vm.Changed += Update;
        }

        private void Update()
        {
            var level = vm.IsRecording ? vm.GetLevels().TakeLast(ShownParts).DefaultIfEmpty(0).Max() : 0;
            double? value = level > 0 ? Math.Max(Minimum, 20 * Math.Log10(level)) : null;
            if (value == volume) return;
            volume = value;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            const double Thickness = 6;
            var top = (Bounds.Height - Thickness) / 2;
            context.FillRectangle(Palette.Item, new Rect(0, top, BarWidth, Thickness), 3);
            if (volume is not double value) return;

            double ToX(double decibels) => (decibels - Minimum) / -Minimum * BarWidth;
            void Draw(double from, double to, IBrush brush)
            {
                if (value > from) context.FillRectangle(brush, new Rect(ToX(from), top, ToX(Math.Min(value, to)) - ToX(from), Thickness), from == Minimum ? 3 : 0);
            }
            Draw(Minimum, High, Palette.GraphicAccent);
            Draw(High, TooHigh, Palette.Snap);
            Draw(TooHigh, 0, Palette.Error);

            var text = new FormattedText($"{Math.Round(value):0} dB".Replace('-', '−'), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, value > TooHigh ? Palette.Error : Palette.DimText);
            context.DrawText(text, new Point(BarWidth + 10, (Bounds.Height - text.Height) / 2));
        }
    }
}
