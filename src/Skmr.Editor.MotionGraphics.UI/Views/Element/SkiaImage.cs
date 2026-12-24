using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views.Element
{
    /// <summary>Shows a picture that is drawn with Skia, directly in the bitmap that is displayed.</summary>
    internal class SkiaImage : Image
    {
        private WriteableBitmap? bitmap;
        private bool isPending;

        /// <summary>Several changes at once are drawn a single time.</summary>
        public event Action? DrawRequested;

        public SkiaImage()
        {
            Stretch = Stretch.Uniform;
            RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.MediumQuality);
        }

        public void RequestDraw()
        {
            if (isPending) return;
            isPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                isPending = false;
                DrawRequested?.Invoke();
            }, DispatcherPriority.Render);
        }

        /// <param name="draw">The canvas still contains the last picture</param>
        public void Draw(PixelSize size, Action<SKCanvas> draw)
        {
            if (bitmap?.PixelSize != size)
            {
                var old = bitmap;
                bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                Source = bitmap;
                old?.Dispose();
            }

            try
            {
                using var buffer = bitmap.Lock();
                var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var surface = SKSurface.Create(info, buffer.Address, buffer.RowBytes);
                draw(surface.Canvas);
            }
            finally
            {
                InvalidateVisual();
            }
        }
    }
}
