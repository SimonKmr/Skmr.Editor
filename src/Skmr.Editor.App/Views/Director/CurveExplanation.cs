using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.App.Directing;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules;
using Skmr.Editor.Director;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Files;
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
        /// <param name="analysis">With the notes</param>
        /// <param name="name">Of the scene or curve below the mouse. A curve is explained together with the first scene that needs it</param>
        /// <param name="seconds">Time in the video</param>
        /// <returns>null if nothing is known there</returns>
        public static CurveExplanation? Create(VideoViewModel video, VideoAnalysis? analysis, VideoRules? rules, string name, double seconds)
        {
            if (analysis is null || video.GetFrameIndex(TimeSpan.FromSeconds(seconds)) is not (>= 0 and var picture)) return null;
            if (rules is null) return new(video, analysis, null, name, picture, null, null);

            var isScene = rules.Explainer.IsScene(name);
            if (!isScene && rules.Explainer.FindScenes(name) is [var first, ..]) (name, isScene) = (first, true);
            var (isUsable, reason) = isScene ? GetUse(rules, name, picture, seconds) : (null, null);
            return new(video, analysis, rules.Explainer, name, picture, isUsable, reason);
        }

        private static (bool? IsUsable, string? Reason) GetUse(VideoRules rules, string scene, int picture, double seconds)
        {
            var time = rules.Analysis.Frames[picture].Time;
            bool Contains(TimeRange range) => range.Start <= time && time < range.End;

            var found = rules.Found.FirstOrDefault(x => x.Name == scene && Contains(x.Range));
            if (rules.Shots.Any(x => x.Start <= seconds && seconds < x.End))
            {
                var other = found is { IsInFilm: true } ? null : rules.Found.FirstOrDefault(x => x.IsInFilm && Contains(x.Range));
                return (true, other is null ? null : $"because of the scene “{other.Name}”");
            }
            if (found is null) return (false, null);
            if (!found.IsInFilm) return (false, "there is no space left in the film");

            // Scenes that touch each other are a single part
            var part = TimeRange.Merge(rules.Found.Where(x => x.IsInFilm).Select(x => x.Range).OrderBy(x => x.Start)).First(Contains);
            var length = rules.GetShot(part).Length;
            // Never rounded up to the length that is needed
            return (false, length < FootageVideo.MinimumLength ? string.Create(CultureInfo.InvariantCulture, $"this part has only {Math.Floor(length * 100) / 100:0.##} s, at least {FootageVideo.MinimumLength:0.#} s are needed")
                : "the last picture of a part, a cut can follow at any time");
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
            if (Analysis.Data.Concat(Analysis.Notes.GetData()).FirstOrDefault(x => x.Expression == Name) is not { } data) return [];
            var value = Analysis.GetValues(data)[Picture];
            return [new(ExplanationKind.Data, Name, Name, value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "unknown") { Data = data, Value = value }];
        }

        /// <summary>What the measured value means</summary>
        public string GetNote(ExplanationStep step)
        {
            if (step.Data is not { } data) return "";
            if (data.IsNote)
            {
                return (data.Kind, step.Value > 0) switch
                {
                    (DataKind.Tag, true) => "a tag of this video",
                    (DataKind.Tag, false) => "not a tag of this video",
                    (DataKind.Marker, true) => "a marker is here",
                    (DataKind.Marker, false) => "no marker is here",
                    (_, true) => "inside of a segment",
                    (_, false) => "outside of the segments",
                };
            }
            if (data.Kind == DataKind.Feature) return step.Value > 0 ? "found in this picture" : "not found in this picture";
            if (Analysis.SoundTracks is { } sounds && data.SoundTrack > 0 && data.SoundTrack >= sounds.Count) return $"this video has no sound {data.SoundTrack + 1}";
            if (!Analysis.Data.Contains(data)) return "not measured yet, the video has to be analyzed again";
            if (data.Measurement == Loudness.MeasurementName) return step.Value is null ? "the sound could not be measured" : $"measured, 0 is silence and {Loudness.Maximum} the maximum";
            if (data.Name != Skmr.Editor.Analyzer.Video.Motion.MeasurementName) return "measured";
            if (step.Value is null) return Picture == 0 ? "the first picture can not be compared with another one" : "not measured";
            return $"measured, the picture changed by {step.Calculation} %{(Picture > 0 ? $" since {GetTime(Picture - 1)}" : "")}";
        }
    }
}
