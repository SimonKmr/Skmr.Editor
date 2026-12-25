using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// Makes a clip shorter or longer, everything after it follows. The beginning of the clip stays at its place, even if its first pictures are cut.
    /// </summary>
    public class RippleTrim
    {
        private readonly Project project;
        private readonly Composition video;
        private readonly Layer clip;
        private readonly bool isStart;
        private readonly IReadOnlySet<Layer> trimmed;
        private readonly Dictionary<Layer, (int Start, int End, float SourceStart)> origin;
        private readonly Action<Layer, int> cutStart;

        // By how many frames the beginning was cut, which does not move the keyframes
        private readonly Dictionary<Layer, int> cut = [];

        // Where the clips that follow begin, earlier than the end if they fade into each other
        private readonly int next;
        private readonly int minimum;
        private readonly int maximum;

        /// <summary>Everything that stays</summary>
        public IReadOnlyCollection<int> SnapFrames { get; }

        /// <param name="minimum">Shortest and longest possible change of the length</param>
        internal RippleTrim(Project project, Layer clip, bool isStart, IReadOnlySet<Layer> trimmed, int minimum, int maximum, Action<Layer, int> cutStart)
        {
            video = project.Main;
            (this.project, this.clip, this.isStart, this.trimmed, this.cutStart) = (project, clip, isStart, trimmed, cutStart);
            origin = video.Layers.ToDictionary(x => x, x => (x.Start, x.End, (x.Element as ITimedElement)?.SourceStart ?? 0));

            next = trimmed.Min(x => Math.Min(x.End, video.GetNext(x)?.Start ?? int.MaxValue));
            // The next clip moves over the end of the previous one otherwise
            foreach (var x in trimmed)
            {
                var overlap = Math.Max(0, x.End - (video.GetNext(x)?.Start ?? int.MaxValue));
                minimum = Math.Max(minimum, Math.Max(x.Start + 1 + overlap, (video.GetPrevious(x)?.End ?? 0) + Math.Max(1, overlap)) - x.End);
            }
            (this.minimum, this.maximum) = (Math.Min(0, minimum), Math.Max(0, maximum));

            var limit = isStart ? clip.Start : next;
            SnapFrames = [.. video.Layers.Where(x => !trimmed.Contains(x) && x.Start < limit).SelectMany(x => new[] { x.Start, x.End })];
        }

        /// <param name="frame">Of the first or the last picture, as if the other clips did not move</param>
        public void MoveTo(int frame)
        {
            // Something was added or deleted meanwhile, the old places do not fit anymore
            if (video.Layers.Count != origin.Count || !video.Layers.All(origin.ContainsKey)) return;
            Restore();
            var (start, end, _) = origin[clip];
            var change = Math.Clamp(isStart ? start - frame : frame - end, minimum, maximum);
            if (change == 0) return;
            if (!isStart)
            {
                if (change > 0) change = Ripple.Move(project, next, change, start, trimmed);
                foreach (var x in trimmed) x.End += change;
                if (change < 0) Ripple.Move(project, next, change, start, trimmed);
            }
            else if (change > 0)
            {
                // Makes the space first
                change = Ripple.Move(project, start + 1, change, start, trimmed, isMovingTrimmed: true);
                foreach (var x in trimmed) Cut(x, -change);
            }
            else
            {
                foreach (var x in trimmed) Cut(x, -change);
                Ripple.Move(project, start - change, change, start, trimmed, isMovingTrimmed: true);
            }
        }

        private void Cut(Layer x, int frames)
        {
            cutStart(x, x.Start + frames);
            cut[x] = frames;
        }

        private void Restore()
        {
            foreach (var (x, (start, end, sourceStart)) in origin)
            {
                if (trimmed.Contains(x))
                {
                    // Its keyframes were only moved if it does not begin where it was cut
                    var offset = start - x.Start + cut.GetValueOrDefault(x);
                    if (offset != 0) x.Shift(offset);
                    if (x.Element is ITimedElement timed) timed.SourceStart = sourceStart;
                    (x.Start, x.End) = (start, end);
                }
                else if (x.Start != start) x.Shift(start - x.Start);
            }
            cut.Clear();
        }
    }
}
