using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Directing
{
    /// <summary>What the rules found in a video</summary>
    /// <param name="Scenes">In the order of the rules and then of the video, they can overlap</param>
    /// <param name="Shots">The parts that can fill gaps</param>
    /// <param name="Tracks">All tracks of the rules</param>
    public record VideoRules(VideoAnalysis Analysis, IReadOnlyList<RuleScene> Scenes, IReadOnlyList<Shot> Shots, IReadOnlyList<AnalysisTrack> Tracks)
    {
        /// <param name="rules">Without problems</param>
        public static VideoRules Create(RuleFile rules, VideoAnalysis analysis)
        {
            var result = rules.Direct(analysis);
            // The value of a picture describes the change since the one before it. After a cut the picture before the high value
            // is therefore the last one that belongs to the scene, although it is visible until the cut.
            var scenes = result.Scenes.Select(x => new RuleScene(x.Name,
                new(x.Range.Start.TotalSeconds, (x.Range.End < analysis.Duration ? x.Range.End - analysis.Interval : x.Range.End).TotalSeconds), x.IsInFilm))
                .Where(x => x.Shot.Length > 0).ToArray();
            var tracks = result.Tracks.Select(x => new AnalysisTrack(new DataInfo(x.Name, DataKind.Measurement), x.Values)).ToArray();
            return new VideoRules(analysis, scenes, FootageVideo.FindShots(scenes), tracks);
        }
    }
}
