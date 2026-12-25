using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Sound;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Globalization;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Sounds
{
    /// <summary>The sound as a waveform, with the full height for the loudest possible sample</summary>
    internal class WaveformRow : ITimelineRow
    {
        private const double Padding = 8;

        private readonly Func<Waveform?> getWaveform;
        private readonly Func<string?> getError;
        private readonly double partsPerPosition;
        private readonly TextBlock peak = new() { FontSize = 11, Foreground = Palette.DimText, TextWrapping = TextWrapping.Wrap };

        public double Height { get; }
        public Control Header { get; }

        /// <param name="positionsPerSecond">Of the timeline</param>
        /// <param name="getError">Shown instead of the volume</param>
        public WaveformRow(Func<Waveform?> getWaveform, int positionsPerSecond, double height, Func<string?>? getError = null)
        {
            this.getWaveform = getWaveform;
            this.getError = getError ?? (() => null);
            partsPerPosition = Waveform.PartsPerSecond / (double)positionsPerSecond;
            Height = height;
            Header = new StackPanel
            {
                Spacing = 3,
                Margin = new(8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = "Sound", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text }, peak },
            };
        }

        public void Refresh()
        {
            var waveform = getWaveform();
            peak.Text = getError() is string error ? error : waveform is null ? "" : waveform.Progress < 1 ? $"Loading, {(int)(waveform.Progress * 100)} %"
                : waveform.Peak == 0 ? "Silent"
                : string.Create(CultureInfo.InvariantCulture, $"Highest {20 * Math.Log10(waveform.Peak):0.0} dB");
        }

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            if (getWaveform() is not Waveform waveform || area.Width <= 0) return;

            var middle = area.Center.Y;
            var height = area.Height / 2 - Padding;
            context.DrawLine(new Pen(Palette.WithAlpha(25)), new Point(0, middle), new Point(area.Width, middle));

            // One bar for every pixel. Files with floating point numbers can be louder than the maximum.
            var end = Math.Min(area.Width, scale.ToX(waveform.Length / partsPerPosition));
            for (double x = Math.Max(0, Math.Floor(scale.ToX(0))); x < end; x++)
            {
                var first = (int)Math.Floor(scale.ToFrame(x) * partsPerPosition);
                var (low, high) = waveform.GetRange(first, Math.Max(first + 1, (int)Math.Floor(scale.ToFrame(x + 1) * partsPerPosition)));
                var top = middle - Math.Min(1, high) * height;
                var bottom = middle - Math.Max(-1, low) * height;
                if (bottom - top > 0) context.FillRectangle(Palette.SoundAccent, new Rect(x, top, 1, Math.Max(1, bottom - top)));
            }
        }
    }
}
