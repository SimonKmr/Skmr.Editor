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
        // The beginning is often black
        public static Bitmap? Create(VideoFile file) => Create(file, file.FrameCount / 10);

        public static Bitmap? Create(VideoFile file, int frameIndex)
        {
            using var frame = new VideoImage();
            frame.Load(file, frameIndex);
            return frame.Image is SKImage image ? Create(image) : null;
        }

        public static Bitmap Create(SKImage image)
        {
            var size = new PixelSize(Math.Max(1, (int)Math.Round(Height * (double)image.Width / image.Height)), Height);
            var bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using var buffer = bitmap.Lock();
            using var target = new SKPixmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), buffer.Address, buffer.RowBytes);
            image.ScalePixels(target, SKFilterQuality.Medium);
            return bitmap;
        }
    }
}
