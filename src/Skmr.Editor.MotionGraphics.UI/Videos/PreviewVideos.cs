using Avalonia.Threading;
using SkiaSharp;
using Skmr.Editor.Engine.Video;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Videos
{
    /// <summary>
    /// Loads the videos of the preview in the background, so that the editor always reacts immediately.
    /// Until a frame is loaded, the previous one is shown. Only used by the UI thread.
    /// </summary>
    internal class PreviewVideos
    {
        // The delegate has to stay the same, otherwise the elements would open their videos again
        private readonly Func<string, IVideoSource> open;
        private readonly List<Source> drawn = [];

        /// <summary>A frame is available, the preview has to be drawn again</summary>
        public event Action? Loaded;

        /// <summary>Why videos of the last drawn frame are missing, null without errors</summary>
        public string? Error => drawn.Select(x => x.Error).FirstOrDefault(x => x is not null);

        public PreviewVideos() => open = path => new Source(this, path);

        /// <summary>Has to be called before the project is drawn.</summary>
        public void Prepare(Project project)
        {
            drawn.Clear();
            foreach (var video in project.Layers.Select(x => x.Element).OfType<Video>()) video.OpenSource = open;
        }

        private sealed class Source(PreviewVideos owner, string path) : IVideoSource
        {
            private VideoFile? file;
            private VideoImage shown = new();
            private VideoImage next = new();
            private TimeSpan requested;
            private bool isLoading;
            private bool isDisposed;

            public string? Error { get; private set; }

            public SKImage? GetImage(TimeSpan time)
            {
                owner.drawn.Add(this);
                requested = time;
                Load();

                if (file is not null && file.GetFrameIndex(time) is null) return null;
                return shown.Image;
            }

            // Frames that are requested while another one is loading are left out, except for the last one
            private async void Load()
            {
                if (isLoading || Error is not null) return;
                if (file is not null && (file.GetFrameIndex(requested) is not int needed || needed == shown.Index)) return;

                isLoading = true;
                var time = requested;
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
                owner.Loaded?.Invoke();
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
}
