using Newtonsoft.Json;
using SkiaSharp;
using Skmr.Editor.Data;
using Skmr.Editor.MotionGraphics.Attributes;
using Skmr.Editor.MotionGraphics.Enums;
using Skmr.Editor.MotionGraphics.Structs;

namespace Skmr.Editor.MotionGraphics.Elements
{
    /// <summary>
    /// Shows a video. <see cref="OpenSource"/> has to be set, because this library does not decode videos itself.
    /// </summary>
    [JsonObject(MemberSerialization.OptIn)]
    public class Video : ITimedElement
    {
        private Func<string, IVideoSource>? openSource;
        private IVideoSource? source;
        private string? sourcePath;

        [JsonProperty] public string VideoPath { get; set; } = String.Empty;

        /// <summary>Time in the video at <see cref="FirstFrame"/>, in seconds</summary>
        [JsonProperty] public float VideoStart { get; set; }

        float ITimedElement.SourceStart { get => VideoStart; set => VideoStart = value; }

        [JsonProperty] public IAttribute<Vec2D> Position { get; set; }

        /// <summary>The video is as large as possible within this size, without being distorted</summary>
        [JsonProperty] public IAttribute<Vec2D> Resolution { get; set; }
        [JsonProperty] public IAttribute<AByte> Alpha { get; set; }

        /// <summary>In percent of the original volume. Only stored here, the sound is mixed separately from the pictures.</summary>
        [JsonProperty] public IAttribute<AFloat> Volume { get; set; }

        [JsonProperty] public HorizontalAlignment HorizontalAlignment { get; set; } = HorizontalAlignment.Right;
        [JsonProperty] public VerticalAlignment VerticalAlignment { get; set; } = VerticalAlignment.Bottom;

        /// <summary>Frame of the sequence at which the video begins</summary>
        [JsonProperty] public int FirstFrame { get; set; }

        /// <summary>Frames per second of the sequence, can be different from the video</summary>
        [JsonProperty] public double Fps { get; set; } = 60;

        /// <summary>Opens the video with this path. It is called when the video is drawn the first time.</summary>
        public Func<string, IVideoSource>? OpenSource
        {
            get => openSource;
            set
            {
                if (openSource == value) return;
                openSource = value;
                CloseSource();
            }
        }

        public Video()
        {
            Position = new InterpolatedAttribute<Vec2D>();
            Resolution = new InterpolatedAttribute<Vec2D>();
            Alpha = new InterpolatedAttribute<AByte>();
            Volume = new StaticAttribute<AFloat>(new AFloat(100));
        }

        public void DrawOn(int frame, SKCanvas canvas)
        {
            var alpha = Alpha.GetFrame(frame).value;
            var size = Resolution.GetFrame(frame);
            if (alpha == 0 || size.x <= 0 || size.y <= 0) return;

            var image = GetImage(frame);
            if (image is null) return;

            var scale = Math.Min(size.x / image.Width, size.y / image.Height);
            var (width, height) = (image.Width * scale, image.Height * scale);

            Vec2D pos = Position.GetFrame(frame);

            switch (HorizontalAlignment)
            {
                case HorizontalAlignment.Left:
                    pos.x -= width;
                    break;
                case HorizontalAlignment.Center:
                    pos.x -= width / 2;
                    break;
            }

            switch (VerticalAlignment)
            {
                case VerticalAlignment.Top:
                    pos.y -= height;
                    break;
                case VerticalAlignment.Center:
                    pos.y -= height / 2;
                    break;
            }

            using var paint = new SKPaint()
            {
                Color = new SKColor(0xFF, 0xFF, 0xFF, alpha),
                IsAntialias = true,
                FilterQuality = scale == 1 ? SKFilterQuality.Low : SKFilterQuality.Medium,
            };
            canvas.DrawImage(image, SKRect.Create(pos.x, pos.y, width, height), paint);
        }

        private SKImage? GetImage(int frame) => GetSource()?.GetImage(TimeSpan.FromSeconds(VideoStart + (frame - FirstFrame) / Fps));

        public void Prepare(int frame) => GetImage(frame);

        public void Release() => CloseSource();

        private IVideoSource? GetSource()
        {
            if (sourcePath != VideoPath)
            {
                CloseSource();
                if (VideoPath.Length > 0 && openSource is not null)
                {
                    source = openSource(VideoPath);
                    sourcePath = VideoPath;
                }
            }
            return source;
        }

        private void CloseSource()
        {
            source?.Dispose();
            source = null;
            sourcePath = null;
        }
    }
}
