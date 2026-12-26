using Avalonia.Media.Imaging;
using SkiaSharp;
using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Engine.Video;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Videos;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.Material.Views.Timeline.Videos;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.App.ViewModels
{
    /// <summary>The most important values of an analysis</summary>
    /// <param name="Data">What was measured</param>
    /// <param name="Curve">The loudness, from 0 to 1. Only a small number of values, empty if it is not known</param>
    public record AnalysisSummary(IReadOnlyList<(DataInfo Info, string Description)> Data, IReadOnlyList<float?> Curve);

    /// <summary>What the lists show about a file</summary>
    /// <param name="Format">For the user, null if it is not known</param>
    /// <param name="Error">Why the file can not be used, null without problems</param>
    /// <param name="IsLoaded">false if the values are missing or can be outdated</param>
    public record FileSummary(Bitmap? Picture = null, TimeSpan? Duration = null, string? Format = null, AnalysisSummary? Analysis = null, string? Error = null, bool IsLoaded = true);

    /// <summary>
    /// Pictures and lengths of the files that are visible. A library can have thousands of files, therefore only the last ones stay in the memory.
    /// </summary>
    public class SummariesViewModel
    {
        private const int MaximumFiles = 400, MaximumWaiting = 200, Workers = 2;
        private const int PictureHeight = 200, CurveLength = 160;

        private static readonly FileSummary empty = new(IsLoaded: false);
        private readonly Dictionary<string, FileSummary> known = new(FilesViewModel.PathComparer);
        // The ones that were needed last are at the end
        private readonly List<string> used = [];
        private readonly List<SourceFile> waiting = [];
        private readonly HashSet<string> loading = new(FilesViewModel.PathComparer);
        private readonly HashSet<string> outdated = new(FilesViewModel.PathComparer);

        /// <summary>Of the file with this path</summary>
        public event Action<string>? Changed;

        /// <returns>Without any values as long as it is loading</returns>
        public FileSummary Get(SourceFile file)
        {
            if (known.TryGetValue(file.Path, out var summary))
            {
                if (used[^1] != file.Path)
                {
                    used.Remove(file.Path);
                    used.Add(file.Path);
                }
                // The old one is shown until the new one is loaded
                if (!outdated.Contains(file.Path)) return summary;
                summary = summary with { IsLoaded = false };
            }
            if (loading.Contains(file.Path)) return summary ?? empty;

            // The ones that are visible now are loaded first
            waiting.RemoveAll(x => x.Path == file.Path);
            waiting.Add(file);
            if (waiting.Count > MaximumWaiting) waiting.RemoveAt(0);
            if (loading.Count < Workers) _ = LoadWaiting();
            return summary ?? empty;
        }

        /// <summary>The file or its analysis changed.</summary>
        public void Reload(string path)
        {
            if (!known.ContainsKey(path) && !loading.Contains(path)) return;
            outdated.Add(path);
            Changed?.Invoke(path);
        }

        /// <summary>Every file can have been changed by another program.</summary>
        public void ReloadAll()
        {
            outdated.UnionWith(known.Keys);
            outdated.UnionWith(loading);
        }

        private async Task LoadWaiting()
        {
            while (waiting.Count > 0)
            {
                var file = waiting[^1];
                waiting.RemoveAt(waiting.Count - 1);
                loading.Add(file.Path);
                outdated.Remove(file.Path);
                var summary = await Task.Run(() => Load(file));
                loading.Remove(file.Path);

                known[file.Path] = summary;
                used.Remove(file.Path);
                used.Add(file.Path);
                if (used.Count > MaximumFiles)
                {
                    known.Remove(used[0]);
                    outdated.Remove(used[0]);
                    used.RemoveAt(0);
                }
                Changed?.Invoke(file.Path);
            }
        }

        private static FileSummary Load(SourceFile file)
        {
            try
            {
                return file.Kind switch
                {
                    FileKind.Video => LoadVideo(file.Path),
                    FileKind.Audio => LoadSound(file.Path),
                    _ => LoadPicture(file.Path),
                };
            }
            catch (Exception e)
            {
                // Damaged files can fail in many ways
                return new(Error: e.Message);
            }
        }

        private static FileSummary LoadVideo(string path)
        {
            var file = VideoFile.Open(path);
            var info = new VideoInfo(file.Width, file.Height, file.FrameRate, file.Duration);
            return new(Thumbnail.Create(file, PictureHeight), file.Duration, VideoTexts.GetFormat(info), LoadAnalysis(path));
        }

        private static FileSummary LoadSound(string path)
        {
            var file = AudioFile.Open(path);
            if (!file.HasSound) throw new NotSupportedException("The file does not contain any sound");
            return new(null, file.Duration, $"{file.SampleRate / 1000.0:0.#} kHz, {VideoTexts.GetDuration(file.Duration)}");
        }

        private static FileSummary LoadPicture(string path)
        {
            using var image = SKImage.FromEncodedData(path) ?? throw new InvalidDataException("The picture can not be read");
            return new(Thumbnail.Create(image, PictureHeight), null, $"{image.Width} × {image.Height}");
        }

        // The video can be used without it
        private static AnalysisSummary? LoadAnalysis(string path)
        {
            try
            {
                var analysisPath = VideoAnalysis.GetPath(path);
                return File.Exists(analysisPath) ? Create(VideoAnalysis.Load(analysisPath)) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static AnalysisSummary Create(VideoAnalysis analysis)
        {
            var data = analysis.Data.Select(x => (x, GraphRow.GetDescription(new AnalysisTrack(x, analysis.GetValues(x))))).ToArray();
            var curve = Array.Empty<float?>();
            if (analysis.Data.FirstOrDefault(x => x.Name == Loudness.MeasurementName && x.Kind == DataKind.Measurement) is { } loudness && analysis.Duration > TimeSpan.Zero)
            {
                // The loudest one of each part, so that short sounds stay visible
                curve = new float?[CurveLength];
                var values = analysis.GetValues(loudness);
                for (int i = 0; i < values.Count; i++)
                {
                    var part = Math.Clamp((int)(analysis.Frames[i].Time / analysis.Duration * CurveLength), 0, CurveLength - 1);
                    if (values[i] is float value) curve[part] = Math.Max(curve[part] ?? 0, value / Loudness.Maximum);
                }
                // Short videos do not have enough values
                for (int i = 1; i < curve.Length; i++) curve[i] ??= curve[i - 1];
            }
            return new(data, curve);
        }
    }
}
