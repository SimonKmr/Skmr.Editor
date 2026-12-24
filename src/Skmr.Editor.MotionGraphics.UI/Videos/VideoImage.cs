using SkiaSharp;
using Skmr.Editor.Engine.Video;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Videos
{
    /// <summary>A frame of a video in the memory, which is reused for the next one.</summary>
    internal sealed class VideoImage : IDisposable
    {
        private SKBitmap? bitmap;

        /// <summary>null if nothing was loaded yet</summary>
        public SKImage? Image { get; private set; }

        /// <summary>The frame that was requested last, -1 if there is none</summary>
        public int Index { get; private set; } = -1;

        /// <summary>Keeps the old picture if the frame is damaged and there is none after it.</summary>
        public void Load(VideoFile file, int index)
        {
            file.TryRead(index, picture =>
            {
                if (bitmap?.Width != picture.Width || bitmap.Height != picture.Height)
                {
                    Dispose();
                    bitmap = new SKBitmap(new SKImageInfo(picture.Width, picture.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                }
                picture.CopyTo(bitmap.GetPixels(), bitmap.RowBytes, file.ColorFormat);

                // Images are immutable for Skia, therefore every frame needs a new one. It uses the pixels of the bitmap.
                Image?.Dispose();
                using var pixels = bitmap.PeekPixels();
                Image = SKImage.FromPixels(pixels);
            });
            Index = index;
        }

        public void Dispose()
        {
            Image?.Dispose();
            bitmap?.Dispose();
            Image = null;
            bitmap = null;
            Index = -1;
        }
    }
}
