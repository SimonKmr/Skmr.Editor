using Skmr.Editor.Analyzer;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Material.Sound;
using Skmr.Editor.Material.Videos;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.ViewModels
{
    public enum AnalysisState { None, Waiting, Running }

    /// <summary>Format of a video</summary>
    public record VideoInfo(int Width, int Height, double FrameRate, TimeSpan Duration);

    /// <summary>Several values of an <see cref="AnalysisTrack"/></summary>
    /// <param name="Count">How many of them are known</param>
    public readonly record struct ValueRange(float Low, float High, double Sum, int Count)
    {
        internal static readonly ValueRange Unknown = new(float.PositiveInfinity, float.NegativeInfinity, 0, 0);

        public float Average => (float)(Sum / Count);

        internal static ValueRange Combine(ValueRange a, ValueRange b) => new(Math.Min(a.Low, b.Low), Math.Max(a.High, b.High), a.Sum + b.Sum, a.Count + b.Count);
    }

    /// <summary>One value of the analysis over the time of the video</summary>
    /// <param name="Values">One for every analyzed picture, null if it is unknown</param>
    public record AnalysisTrack(DataInfo Info, IReadOnlyList<float?> Values)
    {
        public float Minimum { get; } = Math.Min(0, Values.Min() ?? 0);
        public float Maximum { get; } = Math.Max(0, Values.Max() ?? 0);
        public float Average { get; } = Values.Average() ?? 0;

        /// <summary>From 0 to 1, in how many of the pictures it is not 0</summary>
        public double Share { get; } = Values.Count == 0 ? 0 : Values.Count(x => x > 0) / (double)Values.Count;

        // Not needed as long as it is not shown
        private readonly Lazy<ZoomLevels<ValueRange>> levels = new(() => CreateLevels(Values));

        private static ZoomLevels<ValueRange> CreateLevels(IReadOnlyList<float?> values)
        {
            var result = new ZoomLevels<ValueRange>(values.Count, i => values[i] is float x ? new(x, x, x, 1) : ValueRange.Unknown, ValueRange.Combine);
            result.Extend(values.Count);
            return result;
        }

        /// <returns>Several values together, null if all of them are unknown</returns>
        public ValueRange? GetRange(int first, int end) => levels.Value.Get(first, end) is { Count: > 0 } range ? range : null;
    }

    /// <summary>One of the sounds of a video. Only <see cref="VideosViewModel"/> changes it.</summary>
    /// <param name="index">In the file</param>
    /// <param name="name">As it is written in the file, can be empty</param>
    public class SoundTrackViewModel(int index, string name)
    {
        public int Index => index;
        internal string FileName => name;

        /// <summary>null as long as it is being opened, or if it can not be read</summary>
        public Waveform? Waveform { get; internal set; }

        /// <summary>Why it can not be used, null without problems</summary>
        public string? Error { get; internal set; }
    }

    /// <summary>A video of the project or of the opened folder. Only <see cref="VideosViewModel"/> changes it.</summary>
    public class VideoViewModel(string path)
    {
        /// <summary>Positions of the playhead per second</summary>
        public const int PositionsPerSecond = 10;

        public string Path => path;
        public string Name => System.IO.Path.GetFileName(path);

        /// <summary>null as long as it is loading, or if the video can not be used</summary>
        public VideoInfo? Info { get; internal set; }

        /// <summary>A small picture of the video, null as long as it is loading</summary>
        public Avalonia.Media.Imaging.Bitmap? Thumbnail { get; internal set; }

        /// <summary>Why the video can not be used, null without problems</summary>
        public string? Error { get; internal set; }

        /// <summary>Empty as long as they are not known or if there is none. They are loaded when the video is selected.</summary>
        public IReadOnlyList<SoundTrackViewModel> Sounds { get; internal set; } = [];

        /// <summary>The ones that the user has chosen, see <see cref="Files.SoundNames"/></summary>
        internal IReadOnlyDictionary<int, string> SoundNames { get; set; } = Files.SoundNames.Empty;

        /// <summary>Why the name of a sound could not be saved, null without problems</summary>
        public string? SoundNameError { get; internal set; }

        /// <summary>The names mean something, a single sound does not need one</summary>
        public bool HasSeveralSounds => (Sounds.Count > 0 ? Sounds.Count : Analysis?.SoundTracks?.Count ?? 0) > 1;

        /// <summary>Size and date of the file when it was loaded</summary>
        internal (long, DateTime) FileState { get; set; }

        /// <summary>null if the video was not analyzed yet</summary>
        public VideoAnalysis? Analysis { get; private set; }
        public IReadOnlyList<AnalysisTrack> Tracks { get; private set; } = [];

        public AnalysisState State { get; internal set; }

        /// <summary>Completed as soon as the format and the saved analysis are known, or why the video can not be used</summary>
        internal Task Loading { get; set; } = Task.CompletedTask;

        /// <summary><see cref="Loading"/> has begun</summary>
        internal bool IsLoadingRequested { get; set; }

        /// <summary>The next analysis keeps what was found in the pictures</summary>
        internal bool IsOnlySound { get; set; }

        /// <summary>The last analysis was canceled</summary>
        public bool IsCanceled { get; internal set; }

        /// <summary>From 0 to 1</summary>
        public double Progress { get; internal set; }

        /// <summary><see cref="Analysis"/> could not be saved, it only exists here</summary>
        internal bool IsAnalysisUnsaved { get; set; }

        /// <summary>Why the analysis failed or could not be saved, null without problems</summary>
        public string? AnalysisError { get; internal set; }

        /// <summary>The playhead</summary>
        public int Position => (int)(Time.Ticks * PositionsPerSecond / TimeSpan.TicksPerSecond);

        /// <summary>The exact moment of the playhead. While the video is playing it is between two positions</summary>
        public TimeSpan Time { get; internal set; }
        public int Length => Math.Max(1, (int)Math.Ceiling((Info?.Duration.TotalSeconds ?? 0) * PositionsPerSecond));

        /// <param name="track">Index in the file</param>
        public string GetSoundName(int track)
        {
            if (SoundNames.TryGetValue(track, out var chosen)) return chosen;
            var original = track < Sounds.Count ? Sounds[track].FileName : Analysis?.SoundTracks is { } names && track < names.Count ? names[track] : "";
            return original != "" ? original : $"Sound {track + 1}";
        }

        /// <returns>The sound that was measured, null for everything else and if there is only one</returns>
        public string? GetSoundName(DataInfo info) => HasSeveralSounds && info.Kind == DataKind.Measurement && soundMeasurements.Contains(info.Measurement) ? GetSoundName(info.SoundTrack) : null;

        private static readonly HashSet<string> soundMeasurements = [.. Analyzers.All.OfType<SoundMeasurementInfo>().SelectMany(x => x.Data).Select(x => x.Name)];

        internal void SetAnalysis(VideoAnalysis? analysis, IReadOnlyList<AnalysisTrack> tracks) => (Analysis, Tracks) = (analysis, tracks);

        internal static AnalysisTrack[] CreateTracks(VideoAnalysis analysis) => analysis.Data.Select(x => new AnalysisTrack(x, analysis.GetValues(x))).ToArray();

        /// <returns>Index of the analyzed picture that is visible there, -1 if there is none</returns>
        public int GetFrameIndex(TimeSpan time)
        {
            if (Analysis is null) return -1;
            var (low, high) = (0, Analysis.Frames.Count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                // The first picture can be slightly late
                if (Analysis.Frames[middle].Time <= time + TimeSpan.FromMilliseconds(1)) low = middle + 1;
                else high = middle;
            }
            return Math.Max(0, low - 1) is var index && index < Analysis.Frames.Count ? index : -1;
        }
    }
}
