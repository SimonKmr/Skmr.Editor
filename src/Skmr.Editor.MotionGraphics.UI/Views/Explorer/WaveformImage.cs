using Avalonia;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Sound;
using Skmr.Editor.UI.Components;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views.Explorer
{
    /// <summary>A sound in a small picture</summary>
    /// <param name="range">In seconds, null for the whole sound</param>
    internal class WaveformImage(Waveform waveform, Size? size = null, (double Start, double End)? range = null) : IImage
    {
        public Size Size { get; } = size ?? new(108, 61);

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
        {
            var middle = destRect.Center.Y;
            var start = (range?.Start ?? 0) * Waveform.PartsPerSecond;
            var length = range is var (first, end) ? (end - first) * Waveform.PartsPerSecond : waveform.Length;
            // Leaves some space in large pictures
            var padding = destRect.Height > 30 ? 8 : 0;
            for (double x = 4; x < destRect.Width - 4; x += 3)
            {
                int GetPart(double position) => (int)(start + (position - 4) / (destRect.Width - 8) * length);
                var (low, high) = waveform.GetRange(GetPart(x), Math.Max(GetPart(x) + 1, GetPart(x + 3)));
                var height = Math.Max(1, Math.Min(1, Math.Max(-low, high)) * (destRect.Height / 2 - padding));
                context.FillRectangle(Palette.SoundAccent, new Rect(destRect.X + x, middle - height, 2, height * 2));
            }
        }
    }
}
