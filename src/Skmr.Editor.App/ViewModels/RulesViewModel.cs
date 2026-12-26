using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.Analyzer.Video;
using Skmr.Editor.App.Directing;
using Skmr.Editor.App.Models;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules;
using Skmr.Editor.Material.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Skmr.Editor.App.ViewModels
{
    /// <summary>
    /// The rules of the project, and what they find in its analyzed videos. As long as they contain errors, the last version without them is used.
    /// While they are written the editor has its own undo steps, the whole edit is a single one for the project.
    /// </summary>
    public class RulesViewModel
    {
        public const string Extension = "rules";

        // Every analysis contains it, therefore the rules are also right before the first one
        private static readonly DataInfo loudness = new(Loudness.MeasurementName, DataKind.Measurement);
        private static readonly DataInfo[] measurements = [new(Motion.MeasurementName, DataKind.Measurement), loudness];

        private readonly DocumentViewModel document;
        private readonly VideosViewModel videos;
        private readonly Dictionary<VideoViewModel, VideoRules> results = [];
        private readonly NotesViewModel notes;

        // Together with the notes
        private readonly Dictionary<VideoViewModel, VideoAnalysis?> analyses = [];

        // Of the files that were read, null if this was not possible
        private readonly Dictionary<string, string?> files = [];

        private string source;

        private Plan Plan => document.Project.Plan;

        /// <summary>The current text, possibly with problems</summary>
        public RuleFile File { get; private set; }

        /// <summary>What is used. null if the rules never were without problems</summary>
        public RuleFile? Valid { get; private set; }

        /// <summary>What can be used in the rules</summary>
        public IReadOnlyList<DataInfo> Data { get; private set; } = measurements;

        /// <summary>Name of a preset or path of a file</summary>
        public string Source => Plan.Rules.Source;
        public bool IsPreset => RulePresets.Find(Source) is not null;

        /// <summary>The text is different from its source, as far as this can still be read</summary>
        public bool IsChanged => (RulePresets.Find(Source)?.Text ?? ReadSource()) is { } original && original != Plan.Rules.Text;

        /// <summary><see cref="File"/>, the source or what was found changed</summary>
        public event Action? Changed;

        /// <summary>The text was changed by something else than <see cref="Edit"/>. true if it does not belong to the previous text at all</summary>
        public event Action<bool>? Replaced;

        /// <summary>Other parts of the videos can be used</summary>
        public event Action? ResultsChanged;

        public RulesViewModel(DocumentViewModel document, VideosViewModel videos, NotesViewModel notes)
        {
            (this.document, this.videos, this.notes) = (document, videos, notes);
            source = Source;
            File = RuleFile.Parse(Plan.Rules.Text, Data);
            Valid = File.Problems.Count == 0 ? File : null;

            document.Opened += () =>
            {
                Valid = null;
                results.Clear();
                files.Clear();
                Parse();
                Replaced?.Invoke(true);
            };
            // Undo creates the plan again
            document.Changed += change =>
            {
                if ((change & (Change.Values | Change.Structure)) == 0 || File.Text == Plan.Rules.Text && source == Source) return;
                Parse();
                Replaced?.Invoke(false);
            };
            videos.VideosChanged += UpdateData;
            videos.VideoChanged += video =>
            {
                if (!IsKnown(video)) UpdateData();
            };
            notes.Changed += UpdateData;
        }

        private bool IsKnown(VideoViewModel video) => analyses.TryGetValue(video, out var known) && known?.Frames == video.Analysis?.Frames && (known is null || ReferenceEquals(known.Notes, notes.Get(video.Path)));

        private void UpdateData()
        {
            // The notes can also be used before the analysis
            var data = GetData();
            var isDifferent = !data.SequenceEqual(Data);
            if (!isDifferent && videos.Videos.Count == analyses.Count && videos.Videos.All(IsKnown)) return;
            analyses.Clear();
            foreach (var video in videos.Videos) analyses[video] = AddNotes(video);
            foreach (var video in results.Keys.Where(x => !analyses.ContainsKey(x)).ToArray()) results.Remove(video);

            if (isDifferent)
            {
                Data = data;
                Parse();
                // The last rules without errors are still used, with the new data
                if (File.Problems.Count > 0) ResultsChanged?.Invoke();
                return;
            }
            Changed?.Invoke();
            ResultsChanged?.Invoke();
        }

        // Of any sound, such as Track::Loudness_2
        private static readonly Regex usedLoudness = new($@"{loudness.Expression}(_\d+)?\b");

        /// <summary>The rules use the loudness of a sound that was not measured yet when the video was analyzed</summary>
        public bool IsOutdated(VideoViewModel video) => video.Analysis is { } analysis
            && File.Text.Split('\n').SelectMany(x => usedLoudness.Matches(x.Split("//")[0])).Any(x => analysis.Data.All(y => y.Expression != x.Value)
                // Later versions measure all sounds, it does not exist then
                && (x.Value == loudness.Expression || analysis.SoundTracks is null));

        public bool CanAnalyze(VideoViewModel video) => video.State == AnalysisState.None && video.Info is not null && (video.Analysis is null || IsOutdated(video));

        /// <summary>Only measures what the rules can not find in the analysis, and never replaces a complete one.</summary>
        public void Analyze(VideoViewModel video)
        {
            if (!CanAnalyze(video)) return;
            if (IsOutdated(video)) videos.AnalyzeSound(video);
            else videos.Analyze(video);
        }

        // First what the analyzer found
        private DataInfo[] GetData() => [.. measurements.Union(videos.Videos.SelectMany(x => x.Analysis?.Data ?? [])),
            .. videos.Videos.SelectMany(x => notes.Get(x.Path).GetData()).DistinctBy(x => x.FullName, StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Kind).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)];

        /// <returns>With what the user wrote down, null if the video was not analyzed</returns>
        public VideoAnalysis? GetAnalysis(VideoViewModel video) => IsKnown(video) ? analyses[video] : AddNotes(video);

        private VideoAnalysis? AddNotes(VideoViewModel video) => video.Analysis is null ? null : video.Analysis with { Notes = notes.Get(video.Path) };

        private void Parse()
        {
            source = Source;
            File = RuleFile.Parse(Plan.Rules.Text, Data);
            var isValid = File.Problems.Count == 0;
            if (isValid)
            {
                Valid = File;
                results.Clear();
            }
            Changed?.Invoke();
            if (isValid) ResultsChanged?.Invoke();
        }

        /// <returns>null if the video was not analyzed, or if the rules never were without problems. Everything can be used then</returns>
        public VideoRules? Get(VideoViewModel video)
        {
            if (GetAnalysis(video) is not { } analysis || Valid is null) return null;
            if (results.TryGetValue(video, out var known) && ReferenceEquals(known.Analysis, analysis)) return known;
            return results[video] = VideoRules.Create(Valid, analysis);
        }

        #region Changes

        /// <summary>While the text is written, completed by <see cref="Commit"/></summary>
        public void Edit(string text)
        {
            if (text == Plan.Rules.Text) return;
            Plan.Rules = Plan.Rules with { Text = text };
            Parse();
        }

        /// <summary>Completes the edit.</summary>
        public void Commit()
        {
            document.Commit();
            document.Notify(Change.Values);
        }

        private void Set(PlanRules rules)
        {
            if (rules == Plan.Rules) return;
            Plan.Rules = rules;
            Parse();
            Replaced?.Invoke(false);
        }

        /// <param name="value">As written in a rule file</param>
        /// <param name="isCompleted">false while the user is still dragging</param>
        public void SetVariable(string name, string value, bool isCompleted = true)
        {
            Set(Plan.Rules with { Text = File.Change(name, value).Text });
            if (isCompleted) Commit();
        }

        public void Choose(PlanRules preset)
        {
            Set(preset);
            Commit();
        }

        /// <exception cref="IOException"/>
        /// <exception cref="UnauthorizedAccessException"/>
        public void Open(string path)
        {
            var text = Read(path);
            files[path] = text;
            Set(new PlanRules(path, text));
            Commit();
        }

        /// <summary>The rules belong to this file from now on. The project contains them as well, so it can also be opened without the file.</summary>
        /// <exception cref="IOException"/>
        /// <exception cref="UnauthorizedAccessException"/>
        public void Save(string path)
        {
            System.IO.File.WriteAllText(path, Plan.Rules.Text);
            files[path] = Plan.Rules.Text;
            Plan.Rules = Plan.Rules with { Source = source = path };
            Changed?.Invoke();
            Commit();
        }

        private string? ReadSource()
        {
            if (files.TryGetValue(Source, out var known)) return known;
            try
            {
                return files[Source] = Read(Source);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return files[Source] = null;
            }
        }

        private static string Read(string path) => System.IO.File.ReadAllText(path).ReplaceLineEndings("\n");

        #endregion
    }
}
