using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using Skmr.Editor.Engine.Video;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Videos
{
    /// <summary>A small picture that helps to recognize a video</summary>
    internal static class Thumbnail
    {
        private const int Height = 90;

        /// <returns>null if the video can not be decoded</returns>
        public static Bitmap? Create(VideoFile file)
        {
            // The beginning is often black
            using var frame = new VideoImage();
            frame.Load(file, file.FrameCount / 10);
            if (frame.Image is not SKImage image) return null;

            var size = new PixelSize(Math.Max(1, (int)Math.Round(Height * (double)image.Width / image.Height)), Height);
            var bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using var buffer = bitmap.Lock();
            using var target = new SKPixmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), buffer.Address, buffer.RowBytes);
            image.ScalePixels(target, SKFilterQuality.Medium);
            return bitmap;
        }
    }
}
