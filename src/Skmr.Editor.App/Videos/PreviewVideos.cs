using Skmr.Editor.App.Models;
using Skmr.Editor.Material.Videos;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Videos
{
    /// <summary>
    /// The videos of the composition for its preview. Only used by the UI thread.
    /// </summary>
    internal class PreviewVideos
    {
        private readonly List<BackgroundVideoSource> drawn = [];

        /// <summary>A frame is available, the preview has to be drawn again</summary>
        public event Action? Loaded;

        /// <summary>Why videos of the last drawn frame are missing, null without errors</summary>
        public string? Error => drawn.Select(x => x.Error).FirstOrDefault(x => x is not null);

        /// <summary>Has to be used to draw the composition</summary>
        public SequenceContext Context { get; }

        public PreviewVideos() => Context = SequenceContext.Create(path => new BackgroundVideoSource(path, drawn.Add, () => Loaded?.Invoke()));

        /// <summary>Has to be called before the composition is drawn.</summary>
        public void Prepare() => drawn.Clear();
    }
}
