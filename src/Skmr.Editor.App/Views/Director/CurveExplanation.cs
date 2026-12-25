using Skmr.Editor.App.Directing;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Files;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>How a place in a video was rated, shown by an <see cref="ExplanationView"/></summary>
    /// <param name="IsUsable">Whether it can fill a gap, null if no rule decides about it</param>
    /// <param name="Reason">Why, null if the steps already show it</param>
    /// <param name="Picture">The analyzed picture that is visible there</param>
    internal record CurveExplanation(VideoViewModel Video, VideoAnalysis Analysis, RuleExplainer? Explainer, string Name, int Picture, bool? IsUsable, string? Reason)
    {
        /// <param name="name">Of the scene or curve below the mouse. A curve is explained together with the first scene that needs it</param>
        /// <param name="seconds">Time in the video</param>
        /// <returns>null if nothing is known there</returns>
        public static CurveExplanation? Create(VideoViewModel video, VideoRules? rules, string name, double seconds)
        {
            if (video.Analysis is not { } analysis || video.GetFrameIndex(TimeSpan.FromSeconds(seconds)) is not (>= 0 and var picture)) return null;
            if (rules is null) return new(video, analysis, null, name, picture, null, null);

            var isScene = rules.Explainer.IsScene(name);
            if (!isScene && rules.Explainer.FindScenes(name) is [var first, ..]) (name, isScene) = (first, true);
            var (isUsable, reason) = isScene ? GetUse(rules, name, picture, seconds) : (null, null);
            return new(video, analysis, rules.Explainer, name, picture, isUsable, reason);
        }

        private static (bool? IsUsable, string? Reason) GetUse(VideoRules rules, string scene, int picture, double seconds)
        {
            bool Contains(Shot shot) => shot.Start <= seconds && seconds < shot.End;

            var isSelected = rules.Explainer.Explain(scene, picture)?.Steps[0].IsSelected == true;
            if (rules.Shots.Any(Contains))
            {
                return (true, isSelected && rules.Scenes.Any(x => x.Name == scene && x.IsInFilm && Contains(x.Shot)) ? null
                    : $"because of the scene “{rules.Scenes.First(x => x.IsInFilm && Contains(x.Shot)).Name}”");
            }
            if (!isSelected) return (false, null);
            if (rules.Scenes.FirstOrDefault(x => x.Name == scene && Contains(x.Shot)) is not { } found) return (false, "the last picture of a part, a cut can follow at any time");
            return (false, found.IsInFilm ? string.Create(CultureInfo.InvariantCulture, $"this part has only {found.Shot.Length:0.0} s, at least {FootageVideo.MinimumLength:0.#} s are needed") : "there is no space left in the film");
        }

        public string Place => $"{Path.GetFileName(Video.Path)} at {GetTime(Picture)}";

        private string GetTime(int picture)
        {
            var tenths = (long)Math.Round(Analysis.Frames[picture].Time.TotalSeconds * 10);
            return $"{VideoTexts.GetDuration(TimeSpan.FromSeconds(tenths / 10))}.{tenths % 10}";
        }

        /// <summary>Without rules only what was measured</summary>
        public IReadOnlyList<ExplanationStep> GetSteps()
        {
            if (Explainer?.Explain(Name, Picture) is { } explanation) return explanation.Steps;
            if (Analysis.Data.FirstOrDefault(x => RuleInsert.GetText(x) == Name) is not { } data) return [];
            var value = Analysis.GetValues(data)[Picture];
            return [new(ExplanationKind.Data, Name, Name, value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "unknown") { Data = data, Value = value }];
        }

        /// <summary>What the measured value means</summary>
        public string GetNote(ExplanationStep step)
        {
            if (step.Data is not { } data) return "";
            if (data.Kind == DataKind.Feature) return step.Value > 0 ? "found in this picture" : "not found in this picture";
            if (data.Name != Skmr.Editor.Analyzer.Video.Motion.MeasurementName) return "measured";
            if (step.Value is null) return Picture == 0 ? "the first picture can not be compared with another one" : "not measured";
            return $"measured, the picture changed by {step.Calculation} %{(Picture > 0 ? $" since {GetTime(Picture - 1)}" : "")}";
        }
    }
}
