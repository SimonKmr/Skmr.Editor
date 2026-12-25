using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// Moves everything after a change on all tracks, so that picture, sound and titles still fit together.
    /// What begins earlier stays, for example music, and so does everything on tracks that do not take part. Only clips of a group with others on another track follow them.
    /// Everything moves by the same distance: if there is not enough space on one of the tracks, all move less.
    /// </summary>
    internal static class Ripple
    {
        /// <param name="from">Clips that begin here or later are moved. Groups are never torn apart.</param>
        /// <param name="bound">Groups that begin here or earlier stay, and nothing is moved before it</param>
        /// <param name="trimmed">Were just changed, their overlaps with their neighbours stay as they are</param>
        /// <param name="isMovingTrimmed">Otherwise they stay</param>
        /// <returns>By how many frames the clips were moved, at most the offset. Trimmed clips that stay can become longer by the same number.</returns>
        public static int Move(Project project, int from, int offset, int bound, IReadOnlySet<Layer> trimmed, bool isMovingTrimmed = false)
        {
            if (offset == 0) return 0;
            var video = project.Main;
            var moved = FindMoved(project, from, bound, trimmed, isMovingTrimmed);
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

        private static HashSet<Layer> FindMoved(Project project, int from, int bound, IReadOnlySet<Layer> trimmed, bool isMovingTrimmed)
        {
            var following = GetFollowing(project.Main);
            var units = GetUnits(project, trimmed, isMovingTrimmed);
            var moved = units.Where(x => x.Any(trimmed.Contains) ? isMovingTrimmed : x.Any(following.Contains) && x.Any(y => y.Start >= from) && x.All(y => y.Start > bound)).SelectMany(x => x).ToHashSet();

            // If only one of two clips moved, the fade between them would change
            var fading = GetPairs(project.Main).Where(x => x.Previous.End > x.Next.Start && !trimmed.Contains(x.Previous) && !trimmed.Contains(x.Next)).ToArray();
            while (fading.Where(x => moved.Contains(x.Next) != moved.Contains(x.Previous)).ToArray() is { Length: > 0 } torn)
            {
                foreach (var (previous, next) in torn) moved.ExceptWith(units.First(x => x.Contains(moved.Contains(next) ? next : previous)));
            }
            return moved;
        }

        /// <returns>The clips on the tracks that take part, and the others of their groups</returns>
        private static HashSet<Layer> GetFollowing(Composition video)
        {
            var groups = video.Layers.Where(x => x.Group != 0 && x.Track!.IsRippling).Select(x => x.Group).ToHashSet();
            return [.. video.Layers.Where(x => x.Track!.IsRippling || groups.Contains(x.Group))];
        }

        /// <returns>The clips that only move together, usually the groups</returns>
        private static List<Layer[]> GetUnits(Project project, IReadOnlySet<Layer> trimmed, bool isMovingTrimmed)
        {
            var video = project.Main;
            var groups = trimmed.Select(x => x.Group).Where(x => x != 0).ToHashSet();
            var result = video.Layers.Where(x => !trimmed.Contains(x) && !groups.Contains(x.Group)).GroupBy(x => x.Group == 0 ? (object)x : x.Group).Select(x => x.ToArray()).ToList();

            // The group of a trimmed clip has to be divided, because something changes in the middle of it
            var own = video.Layers.Where(x => trimmed.Contains(x) || groups.Contains(x.Group)).ToArray();
            var parts = GroupSounds(project, own);
            if (!isMovingTrimmed) return [.. result, .. parts];

            // What begins inside of the part that was cut stays, like everything else there
            var start = trimmed.Min(x => x.Start);
            var moving = own.Where(x => x.Start >= start).Concat(parts.Where(x => x.Any(trimmed.Contains)).SelectMany(x => x)).ToHashSet();
            result.Add([.. moving]);
            result.AddRange(own.Where(x => !moving.Contains(x)).Select(x => new[] { x }));
            return result;
        }

        /// <returns>Every picture with the sounds that belong to it, and all other clips on their own</returns>
        private static Layer[][] GroupSounds(Project project, IReadOnlyCollection<Layer> clips)
        {
            static bool IsSound(Layer x) => x.Track is { IsAudio: true };
            static int GetOverlap(Layer x, Layer y) => Math.Min(x.End, y.End) - Math.Max(x.Start, y.Start);
            double GetOrigin(Layer x) => x.Element is ITimedElement timed ? timed.SourceStart * project.Fps - x.Start : 0;

            var pictures = clips.Where(x => !IsSound(x)).ToArray();
            // A file can be used several times, usually only one of the pictures is synchronous
            Layer? FindPicture(Layer sound) => pictures.Where(x => x.Group != 0 && x.Group == sound.Group && Composition.IsSameFile(sound, x) && GetOverlap(sound, x) > 0)
                .OrderByDescending(x => Math.Abs(GetOrigin(x) - GetOrigin(sound)) < 0.5).ThenByDescending(x => GetOverlap(sound, x)).FirstOrDefault();
            return [.. clips.GroupBy(x => IsSound(x) ? FindPicture(x) ?? x : x).Select(x => x.ToArray())];
        }

        /// <returns>All neighbours on the same track</returns>
        private static IEnumerable<(Layer Previous, Layer Next)> GetPairs(Composition video) => video.Tracks.SelectMany(track =>
        {
            var clips = video.GetClips(track).OrderBy(x => x.Start).ToArray();
            return clips.Zip(clips.Skip(1));
        });

        /// <summary>Deletes clips and closes the gaps.</summary>
        public static void Delete(Project project, IReadOnlySet<Layer> deleted)
        {
            var video = project.Main;
            // Without the parts in which other clips fade into them
            (int Start, int End) GetGap(Layer clip)
            {
                var others = video.GetClips(clip.Track!).Where(x => !deleted.Contains(x)).ToArray();
                return (others.Where(x => x.Start < clip.Start).Select(x => x.End).Append(clip.Start).Max(),
                    others.Where(x => x.Start > clip.Start).Select(x => x.Start).Append(clip.End).Min());
            }

            // Clips that follow each other are deleted one after the other, but everything at the same time is a single gap. The sounds do not decide about that,
            // because they can begin or end while another picture is visible.
            var gaps = new List<Gap>();
            foreach (var part in GroupSounds(project, [.. deleted.Where(GetFollowing(video).Contains)]).Select(x => (Main: GetGap(x.FirstOrDefault(y => y.Track is not { IsAudio: true }) ?? x[0]), All: x.Select(GetGap).Where(y => y.Start < y.End).ToArray()))
                .Where(x => x.All.Length > 0).OrderBy(x => x.Main.Start))
            {
                var gap = new Gap(part.Main.End, part.All.Min(x => x.Start), part.All.Min(x => x.End), part.All.Max(x => x.End));
                if (gaps.Count > 0 && part.Main.Start < gaps[^1].MainEnd)
                {
                    var last = gaps[^1];
                    gaps[^1] = new Gap(Math.Max(last.MainEnd, gap.MainEnd), Math.Min(last.Start, gap.Start), Math.Min(last.FirstEnd, gap.FirstEnd), Math.Max(last.End, gap.End));
                }
                else gaps.Add(gap);
            }
            video.Layers.RemoveAll(deleted.Contains);

            // From the last to the first one, so that the others stay where they are. A gap can be longer than the first one of its clips,
            // what begins there then limits how far everything moves.
            var none = new HashSet<Layer>();
            foreach (var gap in Enumerable.Reverse(gaps)) Move(project, gap.FirstEnd, gap.Start - gap.End, gap.Start, none);
        }

        /// <param name="MainEnd">Of the picture</param>
        /// <param name="FirstEnd">Of the clip that ends first</param>
        private readonly record struct Gap(int MainEnd, int Start, int FirstEnd, int End);
    }
}
