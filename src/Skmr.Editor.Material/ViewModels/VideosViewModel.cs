using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.Analyzer.Video;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Engine.Video;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Sound;
using Skmr.Editor.Material.Videos;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.ViewModels
{
    /// <summary>What the analyzer can search for in the pictures of a game</summary>
    /// <param name="Create">null if only things are measured that every video has</param>
    public record Game(string Name, Func<IVision>? Create);

    /// <summary>The recordings of the project and of the opened folder, and their analysis</summary>
    public class VideosViewModel
    {
        private static readonly TimeSpan analysisInterval = TimeSpan.FromSeconds(0.2);

        // Of the progress, the sound is much faster
        private const double PictureShare = 0.95;

        private readonly FilesViewModel files;

        // Decoding uses all processors, more at once would only take more memory
        private readonly SemaphoreSlim loading = new(2);
        private readonly List<VideoViewModel> waiting = [];
        private VideoViewModel? running;
        private CancellationTokenSource? cancellation;
        private CancellationTokenSource? soundCancellation;
        private VideoViewModel[] videos = [];

        // Of the folder, only the opened one, the ones that are analyzed, and results that could not be saved
        private VideoViewModel[] others = [];

        public static IReadOnlyList<Game> Games { get; } =
        [
            new("None", null),
            new("Lost Ark", () => new LostArk()),
            new("League of Legends", () => new LeagueOfLegends()),
            new("Valorant", () => new Valorant()),
        ];

        /// <summary>Used by the next analyses</summary>
        public Game Game { get; set; } = Games[0];

        /// <summary>The ones that belong to the project</summary>
        public IReadOnlyList<VideoViewModel> Videos => videos;

        /// <summary>null if the opened file is not a video</summary>
        public VideoViewModel? Selected { get; private set; }
        public bool IsAnalyzing => running is not null;

        public event Action? SelectionChanged;

        /// <summary><see cref="Videos"/> changed</summary>
        public event Action? VideosChanged;

        /// <summary>The playhead of the selected video moved</summary>
        public event Action? PositionChanged;

        /// <summary>Anything else about a video changed</summary>
        public event Action<VideoViewModel>? VideoChanged;

        /// <summary>More of the sound of the selected video was loaded</summary>
        public event Action? SoundChanged;

        public VideosViewModel(FilesViewModel files)
        {
            this.files = files;
            files.ListChanged += Update;
            files.OpenedChanged += Update;
        }

        /// <returns>null if the file does not belong to the project</returns>
        public VideoViewModel? Find(string path) => videos.FirstOrDefault(x => x.Path == path);

        // Videos that remain keep their state
        private void Update()
        {
            var old = videos.Concat(others).ToArray();
            var oldVideos = videos;
            VideoViewModel Get(SourceFile file) => old.FirstOrDefault(x => FilesViewModel.PathComparer.Equals(x.Path, file.Path)) ?? new VideoViewModel(file.Path);

            videos = files.CollectionFiles.Where(x => x.Kind == FileKind.Video).Select(Get).ToArray();
            var selected = files.Opened is { Kind: FileKind.Video } opened
                ? videos.FirstOrDefault(x => FilesViewModel.PathComparer.Equals(x.Path, opened.Path)) ?? Get(opened) : null;
            others = old.Append(selected).OfType<VideoViewModel>().Distinct().Except(videos)
                .Where(x => x == selected || (x.State != AnalysisState.None || x.AnalysisError is not null) && !oldVideos.Contains(x)).ToArray();

            var known = videos.Concat(others).ToArray();
            foreach (var video in old.Except(known)) Cancel(video);
            var isSelectionChanged = Selected != selected;
            Selected = selected;
            if (isSelectionChanged)
            {
                SelectionChanged?.Invoke();
                LoadSound();
            }
            foreach (var video in known.Except(old)) _ = Load(video);
            VideosChanged?.Invoke();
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
                if (!videos.Contains(video) && !others.Contains(video)) return;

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

        // Only of the selected video, because the whole file has to be decoded
        private async void LoadSound()
        {
            soundCancellation?.Cancel();
            if (Selected is not VideoViewModel video || video.Waveform?.Progress == 1) return;

            var token = (soundCancellation = new CancellationTokenSource()).Token;
            void Report()
            {
                if (video == Selected && !token.IsCancellationRequested) SoundChanged?.Invoke();
            }
            // Reported to this thread
            IProgress<int> progress = new Progress<int>(_ => Report());
            video.SoundError = null;
            try
            {
                var file = await Task.Run(() => AudioFile.Open(video.Path), token);
                // Meanwhile it can have been selected again
                token.ThrowIfCancellationRequested();
                if (!file.HasSound) return;
                var waveform = video.Waveform = new Waveform(file.Duration);
                Report();
                await Task.Run(() => waveform.Load(file, () => progress.Report(0), token), token);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested) video.SoundError = e.Message;
            }
            Report();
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
        public void Analyze(VideoViewModel video) => Enqueue(video, false);

        /// <summary>Adds the sound to the analysis and keeps everything that was found in the pictures. Much faster.</summary>
        public void AnalyzeSound(VideoViewModel video) => Enqueue(video, video.Analysis is not null);

        private void Enqueue(VideoViewModel video, bool isOnlySound)
        {
            if (video.State != AnalysisState.None || video.Info is null) return;
            video.IsOnlySound = isOnlySound;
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

            var pictures = video.IsOnlySound ? video.Analysis : null;
            try
            {
                var (analysis, tracks) = await Task.Run(() =>
                {
                    var start = pictures is null ? PictureShare : 0;
                    IVision[] visions = game.Create is null ? [] : [game.Create()];
                    pictures ??= FeatureExtractor.Analyze(VideoFile.Open(video.Path), visions, [new Motion()], analysisInterval, new PartialProgress(progress, 0, start), token);
                    var result = SoundExtractor.Analyze(pictures, video.Path, [new Loudness()], new PartialProgress(progress, start, 1), token);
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

        private class PartialProgress(IProgress<double> whole, double start, double end) : IProgress<double>
        {
            public void Report(double value) => whole.Report(start + (end - start) * value);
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
