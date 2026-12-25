using Avalonia;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Sound;
using Skmr.Editor.UI.Components;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views.Explorer
{
    /// <summary>The whole sound in a small picture</summary>
    internal class WaveformImage(Waveform waveform) : IImage
    {
        public Size Size { get; } = new(108, 61);

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
        {
            var middle = destRect.Center.Y;
            for (double x = 4; x < destRect.Width - 4; x += 3)
            {
                int GetPart(double position) => (int)((position - 4) / (destRect.Width - 8) * waveform.Length);
                var (low, high) = waveform.GetRange(GetPart(x), Math.Max(GetPart(x) + 1, GetPart(x + 3)));
                var height = Math.Max(1, Math.Min(1, Math.Max(-low, high)) * (destRect.Height / 2 - 8));
                context.FillRectangle(Palette.SoundAccent, new Rect(destRect.X + x, middle - height, 2, height * 2));
            }
        }
    }
}
