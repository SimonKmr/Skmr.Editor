using Skmr.Editor.Data.Analysis;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Directing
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

        // Compared to the average of the video
        private const double MaximumMotion = 2.5;

        /// <summary>Everything between cuts and hectic movements, if the video was analyzed. Otherwise the whole video.</summary>
        /// <param name="length">In seconds</param>
        /// <param name="motion">One value for every analyzed picture, null if it is unknown</param>
        public static IReadOnlyList<Shot> FindShots(double length, VideoAnalysis? analysis, IReadOnlyList<float?>? motion)
        {
            if (analysis is null || motion is null || motion.Count == 0) return [new(0, length)];
            // Also works for videos in which nothing moves at all
            var limit = Math.Max(2, (motion.Average() ?? 0) * MaximumMotion);
            var interval = analysis.Interval.TotalSeconds;
            var result = new List<Shot>();
            double start = 0;
            for (int i = 0; i < motion.Count; i++)
            {
                if (motion[i] is not float value || value <= limit) continue;
                // The value describes the change since the picture before it
                var time = analysis.Frames[i].Time.TotalSeconds;
                Add(time - interval);
                start = time;
            }
            Add(length);
            return result.Count > 0 ? result : [new(0, length)];

            void Add(double end)
            {
                end = Math.Min(end, length);
                if (end - start >= MinimumLength) result.Add(new(start, end));
            }
        }
    }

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

        private static Shot? Find(FootageVideo video, double position, double length)
        {
            // Whole ones are better, but a short one is better than nothing
            var shots = video.Shots.Where(x => x.End > position).Select(x => x with { Start = Math.Max(x.Start, position) }).ToArray();
            var shot = shots.FirstOrDefault(x => x.Length >= length) ?? shots.Where(x => x.Length >= FootageVideo.MinimumLength).MaxBy(x => x.Length);
            return shot is null ? null : shot with { End = Math.Min(shot.End, shot.Start + length) };
        }
    }
}
