using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.Material.Sound;
using Skmr.Editor.UI.Components.Timeline;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Skmr.Editor.Material.Views.Timeline.Sounds
{
    /// <summary>The sound as a waveform, with the full height for the loudest possible sample</summary>
    public class WaveformRow : ITimelineRow
    {
        private const double Padding = 8;

        // Parts of the waveform that are drawn together, more than half a second
        private const int FarStep = 64;

        private readonly Func<Waveform?> getWaveform;
        private readonly Func<string?> getError;
        private readonly int positionsPerSecond;
        private readonly TextBlock peak = new() { FontSize = 11, Foreground = Palette.DimText, TextWrapping = TextWrapping.Wrap };

        public double Height { get; }
        public Control Header { get; }

        /// <param name="positionsPerSecond">Of the timeline</param>
        /// <param name="getError">Shown instead of the volume</param>
        public WaveformRow(Func<Waveform?> getWaveform, int positionsPerSecond, double height, Func<string?>? getError = null)
        {
            this.getWaveform = getWaveform;
            this.getError = getError ?? (() => null);
            this.positionsPerSecond = positionsPerSecond;
            Height = height;
            Header = new StackPanel
            {
                Spacing = 3,
                Margin = new(8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = "Sound", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text }, peak },
            };
        }

        public void Refresh() => peak.Text = GetState(getWaveform(), getError());

        /// <summary>How loud it is, or why this is not known</summary>
        public static string GetState(Waveform? waveform, string? error)
        {
            return error is not null ? error : waveform is null ? "" : waveform.Progress < 1 ? $"Loading, {(int)(waveform.Progress * 100)} %"
                : waveform.Peak == 0 ? "Silent"
                : string.Create(CultureInfo.InvariantCulture, $"Highest {20 * Math.Log10(waveform.Peak):0.0} dB");
        }

        public void Draw(DrawingContext context, Rect area, TimelineScale scale) => Draw(context, area, scale, getWaveform(), positionsPerSecond);

        /// <param name="positionsPerSecond">Of the timeline</param>
        public static void Draw(DrawingContext context, Rect area, TimelineScale scale, Waveform? waveform, int positionsPerSecond)
        {
            if (waveform is null || area.Width <= 0) return;

            var partsPerPosition = Waveform.PartsPerSecond / (double)positionsPerSecond;
            var middle = area.Center.Y;
            var height = area.Height / 2 - Padding;
            context.DrawLine(new Pen(Palette.WithAlpha(25)), new Point(0, middle), new Point(area.Width, middle));

            // Far away, where nearly every pixel contains something loud, the usual volume is shown in front of the loudest samples
            var step = ZoomLevels<int>.GetStep(partsPerPosition / scale.PixelsPerFrame);
            if (step >= FarStep)
            {
                using (context.PushOpacity(0.4)) DrawShape(waveform.GetRange, step);
                DrawShape(waveform.GetAverage, step * 2);
                return;
            }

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

            void DrawShape(Func<int, int, (float Low, float High)> getLevel, int step)
            {
                double GetX(int part) => scale.ToX(part / partsPerPosition);
                int GetPart(double x) => (int)Math.Clamp(scale.ToFrame(x) * partsPerPosition, 0, waveform.Known);

                var last = GetPart(area.Width);
                var (upper, lower) = (new List<Point>(), new List<Point>());
                for (int first = GetPart(0) / step * step; first < last; first += step)
                {
                    var (low, high) = getLevel(first, first + step);
                    // At least one pixel for the quietest sounds
                    var top = high > low ? middle - Math.Max(0.5, Math.Min(1, high) * height) : middle;
                    var bottom = high > low ? middle + Math.Max(0.5, Math.Min(1, -low) * height) : middle;
                    var (left, right) = (GetX(first), GetX(Math.Min(first + step, waveform.Known)));
                    upper.AddRange([new(left, top), new(right, top)]);
                    lower.AddRange([new(left, bottom), new(right, bottom)]);
                }
                if (upper.Count == 0) return;
                lower.Reverse();
                context.DrawGeometry(Palette.SoundAccent, null, new PolylineGeometry([.. upper, .. lower], true));
            }
        }
    }
}
