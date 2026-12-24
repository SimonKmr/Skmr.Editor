using SkiaSharp;
using Skmr.Editor.Engine.Video;
using Skmr.Editor.MotionGraphics.Elements;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Videos
{
    /// <summary>Reads videos with the engine and waits for every frame, as it is needed for the export.</summary>
    internal sealed class EngineVideoSource(string path) : IVideoSource
    {
        private readonly VideoFile file = VideoFile.Open(path);
        private readonly VideoImage image = new();

        public static IVideoSource Open(string path) => new EngineVideoSource(path);

        public SKImage? GetImage(TimeSpan time)
        {
            if (file.GetFrameIndex(time) is not int index) return null;
            if (index != image.Index) image.Load(file, index);
            return image.Image;
        }

        public void Dispose() => image.Dispose();
    }
}
