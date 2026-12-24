using Skmr.Editor.Analyzer.ComputerVision;
using Skmr.Editor.Analyzer.Evaluation;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Engine.Video;
using Skmr.Editor.MotionGraphics.UI.Videos;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>What the analyzer can search for in the pictures of a game</summary>
    /// <param name="Create">null if only things are measured that every video has</param>
    public record Game(string Name, Func<IVision>? Create);

    /// <summary>The recordings of the project and their analysis</summary>
    public class VideosViewModel
    {
        private static readonly TimeSpan analysisInterval = TimeSpan.FromSeconds(0.2);
        private static readonly StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        private readonly DocumentViewModel document;

        // Decoding uses all processors, more at once would only take more memory
        private readonly SemaphoreSlim loading = new(2);
        private readonly List<VideoViewModel> waiting = [];
        private VideoViewModel? running;
        private CancellationTokenSource? cancellation;
        private VideoViewModel[] videos = [];

        public static IReadOnlyList<Game> Games { get; } =
        [
            new("None", null),
            new("Lost Ark", () => new LostArk()),
            new("League of Legends", () => new LeagueOfLegends()),
            new("Valorant", () => new Valorant()),
        ];

        /// <summary>Used by the next analyses</summary>
        public Game Game { get; set; } = Games[0];

        public IReadOnlyList<VideoViewModel> Videos => videos;
        public VideoViewModel? Selected { get; private set; }
        public bool IsAnalyzing => running is not null;

        /// <summary>Videos were added or removed</summary>
        public event Action? ListChanged;
        public event Action? SelectionChanged;

        /// <summary>The playhead of the selected video moved</summary>
        public event Action? PositionChanged;

        /// <summary>Anything else about a video changed</summary>
        public event Action<VideoViewModel>? VideoChanged;

        public VideosViewModel(DocumentViewModel document)
        {
            this.document = document;
            document.Changed += change =>
            {
                if (change.HasFlag(Change.Structure)) Update();
            };
        }

        // Also after undo or when another project was opened. Videos that remain keep their state.
        private void Update()
        {
            var paths = document.Project.Videos;
            if (paths.SequenceEqual(videos.Select(x => x.Path))) return;

            var old = videos;
            videos = paths.Select(path => old.FirstOrDefault(x => x.Path == path) ?? new VideoViewModel(path)).ToArray();
            foreach (var video in old.Except(videos)) Cancel(video);

            if (Selected is null || !videos.Contains(Selected))
            {
                var index = Math.Max(0, Array.IndexOf(old, Selected));
                Selected = videos.ElementAtOrDefault(Math.Min(index, videos.Length - 1));
                SelectionChanged?.Invoke();
            }
            ListChanged?.Invoke();
            foreach (var video in videos.Except(old)) _ = Load(video);
        }

        /// <summary>Videos that are already there are only selected.</summary>
        public void Add(IEnumerable<string> paths)
        {
            string? last = null;
            foreach (var path in paths)
            {
                last = document.Project.Videos.FirstOrDefault(x => pathComparer.Equals(x, path));
                if (last is not null) continue;
                document.Project.Videos.Add(last = path);
            }
            if (last is null) return;

            document.Commit();
            document.Notify(Change.Structure);
            Select(videos.First(x => x.Path == last));
        }

        /// <summary>The files are not deleted.</summary>
        public void Remove(VideoViewModel video)
        {
            document.Project.Videos.Remove(video.Path);
            document.Commit();
            document.Notify(Change.Structure);
        }

        public void Select(VideoViewModel video)
        {
            if (video == Selected) return;
            Selected = video;
            SelectionChanged?.Invoke();
        }

        public void GoTo(int position)
        {
            if (Selected is null) return;
            position = Math.Clamp(position, 0, Selected.Length - 1);
            if (position == Selected.Position) return;
            Selected.Position = position;
            PositionChanged?.Invoke();
        }

        #region Loading

        private async Task Load(VideoViewModel video)
        {
            await loading.WaitAsync();
            try
            {
                // Removed again in the meantime
                if (!videos.Contains(video)) return;

                (video.Info, video.Thumbnail) = await Task.Run(() =>
                {
                    var file = VideoFile.Open(video.Path);
                    return (new VideoInfo(file.Width, file.Height, file.FrameRate, file.Duration), Thumbnail.Create(file));
                });
                if (video.State != AnalysisState.Running) await LoadAnalysis(video);
            }
            catch (Exception e)
            {
                video.Error = e.Message;
            }
            finally
            {
                loading.Release();
            }
            VideoChanged?.Invoke(video);
        }

        private static async Task LoadAnalysis(VideoViewModel video)
        {
            var path = VideoAnalysis.GetPath(video.Path);
            try
            {
                var result = await Task.Run(() =>
                {
                    if (!File.Exists(path)) return ((VideoAnalysis?)null, Array.Empty<AnalysisTrack>());
                    var analysis = VideoAnalysis.Load(path);
                    return (analysis, VideoViewModel.CreateTracks(analysis));
                });
                video.SetAnalysis(result.Item1, result.Item2);
            }
            catch (Exception)
            {
                // Damaged or from another program, there are many ways to fail
                video.AnalysisError = "The saved analysis can not be read, analyze the video again";
            }
        }

        #endregion

        #region Analysis

        /// <summary>One video after the other, each of them already uses the whole computer.</summary>
        public void Analyze(VideoViewModel video)
        {
            if (video.State != AnalysisState.None || video.Info is null) return;
            video.State = AnalysisState.Waiting;
            video.AnalysisError = null;
            waiting.Add(video);
            VideoChanged?.Invoke(video);
            if (running is null) _ = AnalyzeWaiting();
        }

        public void AnalyzeAll()
        {
            foreach (var video in videos.Where(x => x.Analysis is null)) Analyze(video);
        }

        public void Cancel(VideoViewModel video)
        {
            if (video == running) cancellation?.Cancel();
            if (!waiting.Remove(video)) return;
            video.State = AnalysisState.None;
            VideoChanged?.Invoke(video);
        }

        public void CancelAll()
        {
            foreach (var video in waiting.ToArray()) Cancel(video);
            cancellation?.Cancel();
        }

        private async Task AnalyzeWaiting()
        {
            while (waiting.Count > 0)
            {
                var video = running = waiting[0];
                waiting.RemoveAt(0);
                using (cancellation = new CancellationTokenSource()) await Analyze(video, Game, cancellation.Token);
                cancellation = null;
                running = null;
                VideoChanged?.Invoke(video);
            }
        }

        private async Task Analyze(VideoViewModel video, Game game, CancellationToken token)
        {
            video.State = AnalysisState.Running;
            video.Progress = 0;
            VideoChanged?.Invoke(video);

            // Created here, so that the progress arrives on this thread. It is reported for every picture.
            var progress = new Progress<double>(value =>
            {
                if (video.State != AnalysisState.Running || value - video.Progress < 0.01) return;
                video.Progress = value;
                VideoChanged?.Invoke(video);
            });

            try
            {
                var (analysis, tracks) = await Task.Run(() =>
                {
                    IVision[] visions = game.Create is null ? [] : [game.Create()];
                    var result = FeatureExtractor.Analyze(VideoFile.Open(video.Path), visions, [new Motion()], analysisInterval, progress, token);
                    return (result, VideoViewModel.CreateTracks(result));
                });
                video.SetAnalysis(analysis, tracks);
                video.AnalysisError = await Task.Run(() => Save(analysis, video.Path));
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                // Missing libraries are only the inner reason
                video.AnalysisError = "The analysis failed: " + e.GetBaseException().Message;
            }
            video.State = AnalysisState.None;
        }

        // It can still be used until the program is closed
        private static string? Save(VideoAnalysis analysis, string videoPath)
        {
            try
            {
                analysis.Save(VideoAnalysis.GetPath(videoPath));
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "The analysis could not be saved: " + e.Message;
            }
        }

        #endregion
    }
}
