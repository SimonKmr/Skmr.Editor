using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Directing
{
    /// <summary>A part of a video, in seconds</summary>
    public record Shot(double Start, double End)
    {
        public double Length => End - Start;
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

        /// <summary>This part is not chosen again.</summary>
        public void Use(string path, double end)
        {
            for (int i = 0; i < videos.Count; i++)
            {
                if (videos[i].Path != path) continue;
                positions[i] = Math.Max(positions[i], end);
                last = i;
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
                positions[index] = shot.End;
                last = index;
                return (videos[index].Path, shot);
            }
            return null;
        }

        /// <summary>For a gap that needs all of it, otherwise something behind the end of a part would be visible.</summary>
        /// <returns>null if no part is long enough</returns>
        public (string Path, Shot Shot)? NextWhole(double length)
        {
            for (int i = 1; i <= 2 * videos.Count; i++)
            {
                var index = (last + i) % videos.Count;
                if (Find(videos[index], i > videos.Count ? 0 : positions[index], length) is not Shot shot || shot.Length < length - 0.001) continue;
                positions[index] = shot.End;
                last = index;
                return (videos[index].Path, shot);
            }
            return null;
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
