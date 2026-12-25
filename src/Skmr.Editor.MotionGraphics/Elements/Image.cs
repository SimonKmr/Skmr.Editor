using Newtonsoft.Json;
using SkiaSharp;
using Skmr.Editor.Data;
using Skmr.Editor.MotionGraphics.Attributes;
using Skmr.Editor.MotionGraphics.Enums;
using Skmr.Editor.MotionGraphics.Structs;

namespace Skmr.Editor.MotionGraphics.Elements
{
    [JsonObject(MemberSerialization.OptIn)]
    public class Image : IReleasable
    {
        [JsonProperty] public string ImagePath { get; set; } = String.Empty;
        [JsonProperty] public IAttribute<AByte> Alpha { get; set; }
        [JsonProperty] public IAttribute<Vec2D> Position { get; set; }

        /// <summary>The picture becomes as large as possible inside of it, 0 for the size of the file</summary>
        [JsonProperty] public IAttribute<Vec2D> Size { get; set; }

        /// <summary>In percent</summary>
        [JsonProperty] public IAttribute<AFloat> Scale { get; set; }

        [JsonProperty] public HorizontalAlignment HorizontalAlignment { get; set; } = HorizontalAlignment.Right;
        [JsonProperty] public VerticalAlignment VerticalAlignment { get; set; } = VerticalAlignment.Bottom;

        private SKBitmap? bitmap;
        private SKImage? scalable;
        private string? bitmapPath;

        public Image()
        {
            Alpha = new InterpolatedAttribute<AByte>();
            Position = new InterpolatedAttribute<Vec2D>();
            Size = new StaticAttribute<Vec2D>(new Vec2D(0, 0));
            Scale = new StaticAttribute<AFloat>(new AFloat(100));
        }

        // The file is only read again when the path changes
        private SKBitmap? GetBitmap()
        {
            if (bitmapPath != ImagePath)
            {
                Release();
                bitmap = File.Exists(ImagePath) ? SKBitmap.Decode(ImagePath) : null;
                bitmapPath = ImagePath;
            }

            return bitmap;
        }

        public void Release()
        {
            scalable?.Dispose();
            bitmap?.Dispose();
            (scalable, bitmap, bitmapPath) = (null, null, null);
        }

        public void DrawOn(int frame, SKCanvas canvas)
        {
            var alpha = Alpha.GetFrame(frame).value;
            if (alpha == 0) return;

            var image = GetBitmap();
            if (image is null) return;

            var scale = Scale.GetFrame(frame).value / 100;
            var size = Size.GetFrame(frame);
            if (size.x > 0 && size.y > 0) scale *= Math.Min(size.x / image.Width, size.y / image.Height);
            if (scale <= 0) return;

            using var paint = new SKPaint();

            Vec2D pos = Position.GetFrame(frame);
            var width = scale == 1 ? image.Width : image.Width * scale;
            var height = scale == 1 ? image.Height : image.Height * scale;

            switch (HorizontalAlignment)
            {
                case HorizontalAlignment.Left:
                    pos.x -= width;
                    break;
                case HorizontalAlignment.Center:
                    pos.x -= scale == 1 ? image.Width / 2 : width / 2;
                    break;
            }

            switch (VerticalAlignment)
            {
                case VerticalAlignment.Top:
                    pos.y -= height;
                    break;
                case VerticalAlignment.Center:
                    pos.y -= scale == 1 ? image.Height / 2 : height / 2;
                    break;
            }

            paint.IsStroke = true;
            if (alpha != 255) paint.Color = new SKColor(0xFF, 0xFF, 0xFF, alpha);

            if (scale == 1)
            {
                canvas.DrawBitmap(image, pos.x, pos.y, paint);
                return;
            }

            // Skia keeps smaller versions of an image, but not of a bitmap
            image.SetImmutable();
            scalable ??= SKImage.FromBitmap(image);
            paint.FilterQuality = SKFilterQuality.Medium;
            canvas.DrawImage(scalable, SKRect.Create(pos.x, pos.y, width, height), paint);
        }
    }
}
