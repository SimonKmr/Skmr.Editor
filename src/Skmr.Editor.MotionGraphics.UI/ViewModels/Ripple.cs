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
        /// <param name="bound">Groups that begin here or earlier stay, and nothing is moved before it</param>
        /// <param name="trimmed">Were just changed, their overlaps with their neighbours stay as they are</param>
        /// <param name="isMovingTrimmed">Otherwise they stay</param>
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
            var units = GetUnits(video, trimmed, isMovingTrimmed);
            var moved = units.Where(x => x.Any(trimmed.Contains) ? isMovingTrimmed : x.Any(y => y.Start >= from) && x.All(y => y.Start > bound)).SelectMany(x => x).ToHashSet();

            // If only one of two clips moved, the fade between them would change
            var fading = GetPairs(video).Where(x => x.Previous.End > x.Next.Start && !trimmed.Contains(x.Previous) && !trimmed.Contains(x.Next)).ToArray();
            while (fading.Where(x => moved.Contains(x.Next) != moved.Contains(x.Previous)).ToArray() is { Length: > 0 } torn)
            {
                foreach (var (previous, next) in torn) moved.ExceptWith(units.First(x => x.Contains(moved.Contains(next) ? next : previous)));
            }
            return moved;
        }

        /// <returns>The clips that only move together, usually the groups</returns>
        private static List<Layer[]> GetUnits(Composition video, IReadOnlySet<Layer> trimmed, bool isMovingTrimmed)
        {
            var groups = trimmed.Select(x => x.Group).Where(x => x != 0).ToHashSet();
            var result = video.Layers.Where(x => !trimmed.Contains(x) && !groups.Contains(x.Group)).GroupBy(x => x.Group == 0 ? (object)x : x.Group).Select(x => x.ToArray()).ToList();

            // The group of a trimmed clip has to be divided, because something changes in the middle of it
            var own = video.Layers.Where(x => trimmed.Contains(x) || groups.Contains(x.Group)).ToArray();
            if (isMovingTrimmed)
            {
                var start = trimmed.Min(x => x.Start);
                result.Add([.. own.Where(x => x.End > start)]);
                result.AddRange(own.Where(x => x.End <= start).Select(x => new[] { x }));
                return result;
            }

            // Every sound belongs to the picture of the same file with which it has the most in common
            static int GetOverlap(Layer x, Layer y) => Math.Min(x.End, y.End) - Math.Max(x.Start, y.Start);
            var pictures = own.Where(x => x.Track is not { IsAudio: true }).ToArray();
            result.AddRange(own.GroupBy(x => x.Track is not { IsAudio: true } ? x
                : pictures.Where(y => Composition.IsSameFile(x, y) && GetOverlap(x, y) > 0).MaxBy(y => GetOverlap(x, y)) ?? x).Select(x => x.ToArray()));
            return result;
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

            // From the last to the first one, so that the others stay where they are. A gap can be longer than the first one of its clips,
            // what begins there then limits how far everything moves.
            var none = new HashSet<Layer>();
            foreach (var (start, end) in Merge(gaps).Reverse()) Move(video, gaps.Where(x => x.Start >= start && x.End <= end).Min(x => x.End), start - end, start, none);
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
