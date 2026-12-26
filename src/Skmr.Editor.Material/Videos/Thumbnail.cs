using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using Skmr.Editor.Engine.Video;
using System;

namespace Skmr.Editor.Material.Videos
{
    /// <summary>A small picture that helps to recognize a video</summary>
    public static class Thumbnail
    {
        public const int StandardHeight = 90;

        /// <returns>null if the video can not be decoded</returns>
        // The beginning is often black
        public static Bitmap? Create(VideoFile file, int height = StandardHeight) => CreateFrame(file, file.FrameCount / 10, height);

        public static Bitmap? CreateFrame(VideoFile file, int frameIndex, int height = StandardHeight)
        {
            using var frame = new VideoImage();
            frame.Load(file, frameIndex);
            return frame.Image is SKImage image ? Create(image, height) : null;
        }

        /// <param name="bitmap">From this class</param>
        internal static byte[] Encode(Bitmap bitmap)
        {
            using var buffer = ((WriteableBitmap)bitmap).Lock();
            using var pixels = new SKPixmap(new SKImageInfo(buffer.Size.Width, buffer.Size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), buffer.Address, buffer.RowBytes);
            using var data = pixels.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        public static Bitmap Create(SKImage image, int height = StandardHeight)
        {
            var size = new PixelSize(Math.Max(1, (int)Math.Round(height * (double)image.Width / image.Height)), height);
            var bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using var buffer = bitmap.Lock();
            using var target = new SKPixmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), buffer.Address, buffer.RowBytes);
            image.ScalePixels(target, SKFilterQuality.Medium);
            return bitmap;
        }
    }
}
