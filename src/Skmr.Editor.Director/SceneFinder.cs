using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director
{
    /// <summary>
    /// Decides which parts of a video are interesting. Only uses the features that were already found,
    /// so other settings can be tried without analyzing the video again.
    /// </summary>
    public class SceneFinder(IScoreing scoring)
    {
        /// <summary>Pictures with at least this score are interesting</summary>
        public float MinimumScore { get; set; } = 1;

        /// <summary>Interruptions up to this length do not split a scene</summary>
        public TimeSpan MaximumGap { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>Shorter scenes are left out, measured without the margin</summary>
        public TimeSpan MinimumDuration { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>Added before and after every scene</summary>
        public TimeSpan Margin { get; set; } = TimeSpan.FromSeconds(1);

        public bool IsInteresting(FrameInfo frame) => scoring.Evaluate(frame) >= MinimumScore;

        /// <returns>In the order of the video, without overlaps</returns>
        public IReadOnlyList<Scene> FindScenes(VideoAnalysis analysis)
        {
            var scenes = new List<Scene>();
            foreach (var frame in analysis.Frames)
            {
                var score = scoring.Evaluate(frame);
                if (score >= MinimumScore) Add(scenes, new Scene(frame.Time, frame.Time + analysis.Interval, score), MaximumGap);
            }

            var result = new List<Scene>();
            foreach (var scene in scenes.Where(x => x.Duration >= MinimumDuration))
            {
                var start = scene.Start - Margin;
                var end = scene.End + Margin;
                Add(result, scene with
                {
                    Start = start < TimeSpan.Zero ? TimeSpan.Zero : start,
                    End = end > analysis.Duration ? analysis.Duration : end,
                }, TimeSpan.Zero);
            }
            return result;
        }

        // Extends the last scene if the distance is small enough
        private static void Add(List<Scene> scenes, Scene scene, TimeSpan maximumGap)
        {
            if (scenes.Count > 0 && scene.Start - scenes[^1].End <= maximumGap)
            {
                var last = scenes[^1];
                scenes[^1] = new Scene(last.Start, scene.End, Math.Max(last.Score, scene.Score));
            }
            else
            {
                scenes.Add(scene);
            }
        }
    }
}
