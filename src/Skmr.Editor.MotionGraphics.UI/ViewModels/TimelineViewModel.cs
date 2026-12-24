using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <param name="Property">null for the row of the layer itself</param>
    public record TimelineRow(Layer Layer, AnimatedProperty? Property);

    /// <summary>What the timeline shows</summary>
    public class TimelineViewModel
    {
        private readonly DocumentViewModel document;
        private readonly PlaybackViewModel playback;

        public TimelineViewModel(DocumentViewModel document, PlaybackViewModel playback)
        {
            this.document = document;
            this.playback = playback;
        }

        public IEnumerable<TimelineRow> GetRows()
        {
            foreach (var layer in document.Project.Layers)
            {
                yield return new TimelineRow(layer, null);
                if (!layer.IsExpanded) continue;
                foreach (var property in layer.AnimatedProperties) yield return new TimelineRow(layer, property);
            }
        }

        /// <summary>Frames that things can snap to while they are moved</summary>
        public IEnumerable<int> GetSnapFrames(IReadOnlyCollection<KeyframeModel> ignored, bool includePlayhead = true, Layer? ignoredLayer = null)
        {
            var frames = GetRows()
                .Where(x => x.Property is not null)
                .SelectMany(x => x.Property!.Keyframes)
                .Where(x => !ignored.Contains(x))
                .Select(x => x.Frame)
                .Concat(document.Project.Layers.Where(x => x != ignoredLayer).SelectMany(x => new[] { x.Start, x.End }))
                .Append(0)
                .Append(document.Project.Length - 1);
            return includePlayhead ? frames.Append(playback.CurrentFrame) : frames;
        }

        /// <summary>Jumps to the next keyframe or the start or end of a layer that is shown in the timeline.</summary>
        public void GoToNextPoint(bool forward)
        {
            var frames = GetSnapFrames([], includePlayhead: false);
            var target = forward
                ? frames.Where(x => x > playback.CurrentFrame).DefaultIfEmpty(playback.CurrentFrame).Min()
                : frames.Where(x => x < playback.CurrentFrame).DefaultIfEmpty(playback.CurrentFrame).Max();
            playback.GoTo(target);
        }
    }
}
