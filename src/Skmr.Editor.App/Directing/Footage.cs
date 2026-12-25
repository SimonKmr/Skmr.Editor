using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Directing
{
    /// <summary>A part of a video, in seconds</summary>
    public record Shot(double Start, double End)
    {
        // Otherwise 1.4 - 0.4 would be shorter than 1
        public double Length => Math.Round(End - Start, 6);
    }

    /// <summary>A video that can be used to fill gaps, at least as long as <see cref="MinimumLength"/></summary>
    /// <param name="Shots">Its usable parts, in their order</param>
    public record FootageVideo(string Path, IReadOnlyList<Shot> Shots)
    {
        // Shorter parts would only be a flash
        public const double MinimumLength = 1;
    }

    /// <summary>What a rule found in a video</summary>
    /// <param name="Name">Of the rule</param>
    /// <param name="IsInFilm">false if the rules leave it out because there is too much</param>
    public record RuleScene(string Name, Shot Shot, bool IsInFilm);

    /// <summary>Chooses parts of the videos, so that they change and nothing is repeated until everything was used.</summary>
    internal class Footage(IReadOnlyList<FootageVideo> videos)
    {
        private readonly double[] positions = new double[videos.Count];
        private int last = -1;

        // In their order, to repeat first what was not visible for the longest time
        private readonly List<(int Video, double Start, double End)> used = [];

        /// <summary>This part is not chosen again.</summary>
        public void Use(string path, double end)
        {
            for (int i = 0; i < videos.Count; i++)
            {
                if (videos[i].Path != path) continue;
                positions[i] = Math.Max(positions[i], end);
                last = i;
                used.Add((i, Math.Max(0, end - FootageVideo.MinimumLength), end));
            }
        }

        /// <param name="length">The wanted one in seconds, the result can be shorter</param>
        /// <returns>null if there are no videos</returns>
        public (string Path, Shot Shot)? Next(double length)
        {
            // Every video has another chance from its beginning
            for (int i = 1; i <= 2 * videos.Count; i++)
            {
                var index = (last + i) % videos.Count;
                if (i > videos.Count) positions[index] = 0;
                if (Find(videos[index], positions[index], length) is not Shot shot) continue;
                // Not directly again if there is something behind it
                if (i > videos.Count && used.Count > 0 && used[^1] is var previous && previous.Video == index && previous.Start < shot.End && previous.End > shot.Start)
                {
                    shot = Find(videos[index], previous.End, length) ?? shot;
                }
                return Take(index, shot);
            }
            return null;
        }

        private (string Path, Shot Shot) Take(int index, Shot shot)
        {
            positions[index] = Math.Max(positions[index], shot.End);
            last = index;
            used.Add((index, shot.Start, shot.End));
            return (videos[index].Path, shot);
        }

        /// <summary>For a gap that needs all of it, otherwise something behind the end of a part would be visible.</summary>
        /// <returns>null if no part is long enough, except for the one that was chosen last</returns>
        public (string Path, Shot Shot)? NextWhole(double length)
        {
            for (int i = 1; i <= videos.Count; i++)
            {
                var index = (last + i) % videos.Count;
                if (Find(videos[index], positions[index], length) is Shot shot && IsWhole(shot)) return Take(index, shot);
            }

            var known = Enumerable.Range(0, videos.Count)
                .SelectMany(index => videos[index].Shots.Where(IsWhole).Select(x => (Index: index, Shot: x with { End = Math.Min(x.End, x.Start + length) })))
                .Select(x => (x.Index, x.Shot, LastUse: used.FindLastIndex(y => y.Video == x.Index && y.Start < x.Shot.End && y.End > x.Shot.Start)))
                .Where(x => x.LastUse < 0 || x.LastUse < used.Count - 1)
                .OrderBy(x => x.LastUse).ToArray();
            return known.Length > 0 ? Take(known[0].Index, known[0].Shot) : null;

            bool IsWhole(Shot shot) => shot.Length >= length - 0.001;
        }

        private static Shot? Find(FootageVideo video, double position, double length)
        {
            // Whole ones are better, but a short one is better than nothing
            var shots = video.Shots.Where(x => x.End > position).Select(x => x with { Start = Math.Max(x.Start, position) }).ToArray();
            var shot = shots.FirstOrDefault(x => x.Length >= length) ?? shots.Where(x => x.Length >= FootageVideo.MinimumLength).MaxBy(x => x.Length);
            return shot is null ? null : shot with { End = Math.Min(shot.End, shot.Start + length) };
        }
    }
}
