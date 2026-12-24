using SkiaSharp;
using Skmr.Editor.Engine.Video;
using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Videos
{
    /// <summary>
    /// Loads the frames of a video in the background, so that the editor always reacts immediately.
    /// Until a frame is loaded, the previous one is shown. Only used by the UI thread.
    /// </summary>
    /// <param name="requested">Called when a frame is needed</param>
    /// <param name="loaded">A frame or an error is available</param>
    internal sealed class BackgroundVideoSource(string path, Action<BackgroundVideoSource> requested, Action loaded) : IVideoSource
    {
        private VideoFile? file;
        private VideoImage shown = new();
        private VideoImage next = new();
        private TimeSpan requestedTime;
        private bool isLoading;
        private bool isDisposed;

        public string? Error { get; private set; }

        public SKImage? GetImage(TimeSpan time)
        {
            requested(this);
            requestedTime = time;
            Load();

            if (file is not null && file.GetFrameIndex(time) is null) return null;
            return shown.Image;
        }

        // Frames that are requested while another one is loading are left out, except for the last one
        private async void Load()
        {
            if (isLoading || Error is not null) return;
            if (file is not null && (file.GetFrameIndex(requestedTime) is not int needed || needed == shown.Index)) return;

            isLoading = true;
            var time = requestedTime;
            try
            {
                file = await Task.Run(() =>
                {
                    var result = file ?? VideoFile.Open(path);
                    if (result.GetFrameIndex(time) is int index) next.Load(result, index);
                    return result;
                });
            }
            catch (Exception e)
            {
                Error = $"{Path.GetFileName(path)}: {e.Message}";
            }
            isLoading = false;

            if (isDisposed)
            {
                DisposeImages();
                return;
            }

            if (Error is null && next.Index >= 0) (shown, next) = (next, shown);
            loaded();
        }

        public void Dispose()
        {
            isDisposed = true;
            if (!isLoading) DisposeImages();
        }

        private void DisposeImages()
        {
            shown.Dispose();
            next.Dispose();
        }
    }
}
