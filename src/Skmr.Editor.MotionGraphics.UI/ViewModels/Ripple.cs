using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// Moves everything after a change on all tracks, so that picture, sound and titles still fit together.
    /// What begins earlier stays, for example music. Everything moves by the same distance: if there is not enough space on one of the tracks, all move less.
    /// </summary>
    internal static class Ripple
    {
        /// <param name="from">Clips that begin here or later are moved. Groups are never torn apart.</param>
        /// <param name="bound">Groups that begin earlier stay, and nothing is moved before it</param>
        /// <param name="trimmed">Were just changed, their overlaps with their neighbours stay as they are</param>
        /// <param name="isMovingTrimmed">Otherwise they stay, and the others of their group are moved on their own</param>
        /// <returns>By how many frames the clips were moved, at most the offset. Trimmed clips that stay can become longer by the same number.</returns>
        public static int Move(Composition video, int from, int offset, int bound, IReadOnlySet<Layer> trimmed, bool isMovingTrimmed = false)
        {
            if (offset == 0) return 0;
            var moved = FindMoved(video, from, bound, trimmed, isMovingTrimmed);
            if (isMovingTrimmed && !trimmed.All(moved.Contains)) return 0;

            var distance = Math.Abs(offset);
            if (offset < 0) distance = moved.Select(x => x.Start - bound).Append(distance).Min();
            else distance = moved.Select(x => Project.MaximumLength - x.End).Append(distance).Min();
            foreach (var (previous, next) in GetPairs(video))
            {
                // The one that stays is before the moved one, or after it
                var isPossible = offset < 0 ? moved.Contains(next) && !moved.Contains(previous) && !trimmed.Contains(previous) && !trimmed.Contains(next)
                    : (moved.Contains(previous) || trimmed.Contains(previous)) && !moved.Contains(next);
                if (isPossible) distance = Math.Min(distance, next.Start - previous.End);
            }
            distance = Math.Max(0, distance) * Math.Sign(offset);
            if (distance != 0) foreach (var clip in moved) clip.Shift(distance);
            return distance;
        }

        private static HashSet<Layer> FindMoved(Composition video, int from, int bound, IReadOnlySet<Layer> trimmed, bool isMovingTrimmed)
        {
            var separate = isMovingTrimmed ? [] : trimmed.Select(x => x.Group).ToHashSet();
            var groups = video.Layers.Where(x => isMovingTrimmed || !trimmed.Contains(x))
                .GroupBy(x => x.Group == 0 || separate.Contains(x.Group) ? (object)x : x.Group)
                .Select(x => x.ToArray()).ToArray();
            var moved = groups.Where(x => x.Any(y => y.Start >= from) && x.All(y => y.Start >= bound)).SelectMany(x => x).ToHashSet();

            // A clip that fades from one that stays also stays, otherwise the fade would change
            var fading = GetPairs(video).Where(x => x.Previous.End > x.Next.Start && !trimmed.Contains(x.Previous) && !trimmed.Contains(x.Next)).ToArray();
            while (fading.Where(x => moved.Contains(x.Next) && !moved.Contains(x.Previous)).Select(x => x.Next).ToArray() is { Length: > 0 } staying)
            {
                foreach (var clip in staying) moved.ExceptWith(groups.First(x => x.Contains(clip)));
            }
            return moved;
        }

        /// <returns>All neighbours on the same track</returns>
        private static IEnumerable<(Layer Previous, Layer Next)> GetPairs(Composition video) => video.Tracks.SelectMany(track =>
        {
            var clips = video.GetClips(track).OrderBy(x => x.Start).ToArray();
            return clips.Zip(clips.Skip(1));
        });

        /// <summary>Deletes clips and closes the gaps.</summary>
        public static void Delete(Composition video, IReadOnlySet<Layer> deleted)
        {
            // Without the parts in which other clips fade into them
            var gaps = new List<(int Start, int End)>();
            foreach (var clip in deleted)
            {
                var others = video.GetClips(clip.Track!).Where(x => !deleted.Contains(x)).ToArray();
                var start = others.Where(x => x.Start < clip.Start).Select(x => x.End).Append(clip.Start).Max();
                var end = others.Where(x => x.Start > clip.Start).Select(x => x.Start).Append(clip.End).Min();
                if (start < end) gaps.Add((start, end));
            }
            video.Layers.RemoveAll(deleted.Contains);

            // From the last to the first one, so that the others stay where they are. What begins at the end of any of them has to move, even if another one is longer.
            var none = new HashSet<Layer>();
            foreach (var (start, end) in Merge(gaps).Reverse())
            {
                var ends = gaps.Select(x => x.End).Where(x => x > start && x <= end).Append(start).Distinct().OrderDescending().ToArray();
                for (int i = 0; i < ends.Length - 1; i++) Move(video, ends[i], ends[i + 1] - ends[i], start, none);
            }
        }

        private static IEnumerable<(int Start, int End)> Merge(IEnumerable<(int Start, int End)> ranges)
        {
            var result = new List<(int Start, int End)>();
            foreach (var range in ranges.OrderBy(x => x.Start))
            {
                if (result.Count > 0 && range.Start <= result[^1].End) result[^1] = (result[^1].Start, Math.Max(result[^1].End, range.End));
                else result.Add(range);
            }
            return result;
        }
    }
}
