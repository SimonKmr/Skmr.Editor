using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Videos
{
    /// <summary>
    /// The videos of the composition for its preview. Only used by the UI thread.
    /// </summary>
    internal class PreviewVideos
    {
        // The delegate has to stay the same, otherwise the elements would open their videos again
        private readonly Func<string, IVideoSource> open;
        private readonly List<BackgroundVideoSource> drawn = [];

        /// <summary>A frame is available, the preview has to be drawn again</summary>
        public event Action? Loaded;

        /// <summary>Why videos of the last drawn frame are missing, null without errors</summary>
        public string? Error => drawn.Select(x => x.Error).FirstOrDefault(x => x is not null);

        public PreviewVideos() => open = path => new BackgroundVideoSource(path, drawn.Add, () => Loaded?.Invoke());

        /// <summary>Has to be called before the project is drawn.</summary>
        public void Prepare(Project project)
        {
            drawn.Clear();
            foreach (var video in project.Layers.Select(x => x.Element).OfType<Video>()) video.OpenSource = open;
        }
    }
}
