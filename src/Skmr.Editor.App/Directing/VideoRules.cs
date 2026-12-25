using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director;
using Skmr.Editor.Director.Rules;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Directing
{
    /// <summary>What the rules found in a video</summary>
    /// <param name="HasScenes">Otherwise nothing is chosen, and everything in the video can be used</param>
    /// <param name="Scenes">In the order of the rules and then of the video, they can overlap</param>
    /// <param name="Shots">The parts that can fill gaps, without overlaps</param>
    /// <param name="Tracks">All tracks of the rules</param>
    /// <param name="Explainer">How the values were calculated</param>
    public record VideoRules(VideoAnalysis Analysis, bool HasScenes, IReadOnlyList<RuleScene> Scenes, IReadOnlyList<Shot> Shots, IReadOnlyList<AnalysisTrack> Tracks, RuleExplainer Explainer)
    {
        /// <param name="rules">Without problems</param>
        public static VideoRules Create(RuleFile rules, VideoAnalysis analysis)
        {
            var result = rules.Direct(analysis);
            var times = analysis.Frames.Select(x => x.Time).ToArray();
            var hasScenes = rules.Definitions.Any(x => x.Kind == DefinitionKind.Scene);
            return new VideoRules(analysis, hasScenes,
                [.. result.Scenes.Select(x => new RuleScene(x.Name, GetShot(x.Range), x.IsInFilm)).Where(x => x.Shot.Length > 0)],
                [.. result.Clips.Select(GetShot).Where(x => x.Length >= FootageVideo.MinimumLength)],
                [.. result.Tracks.Select(x => new AnalysisTrack(new DataInfo(x.Name, DataKind.Measurement), x.Values))],
                rules.CreateExplainer(analysis));

            // The value of a picture describes the change since the one before it. A cut is therefore somewhere between the last
            // picture of the scene and the next one, and only until this last picture it is certain that it is not visible.
            Shot GetShot(TimeRange range)
            {
                var next = Array.BinarySearch(times, range.End);
                if (next < 0) next = ~next;
                return new Shot(range.Start.TotalSeconds, (next < times.Length ? times[next - 1] : range.End).TotalSeconds);
            }
        }
    }
}
