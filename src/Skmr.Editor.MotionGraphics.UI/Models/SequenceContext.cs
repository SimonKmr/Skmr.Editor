using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Videos;
using System;
using System.Collections.Immutable;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>How a composition is drawn, also applies to the ones that are used in it</summary>
    /// <param name="OpenVideo">Has to stay the same, otherwise the videos are opened again</param>
    /// <param name="Parents">The compositions that contain this one. None of them can be drawn in it again, it would never end.</param>
    public record SequenceContext(Func<string, IVideoSource> OpenVideo, ImmutableStack<Composition> Parents)
    {
        /// <summary>Waits for every picture of a video</summary>
        public static SequenceContext Default { get; } = Create(EngineVideoSource.Open);

        public static SequenceContext Create(Func<string, IVideoSource> openVideo) => new(openVideo, []);
    }
}
