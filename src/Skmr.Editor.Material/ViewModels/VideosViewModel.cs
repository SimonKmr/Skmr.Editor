using Skmr.Editor.Analyzer;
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
using Avalonia.Threading;

namespace Skmr.Editor.Material.ViewModels
{
    /// <summary>The recordings of the project and of the opened folder, and their analysis</summary>
    public class VideosViewModel
    {
        private readonly FilesViewModel files;
        private readonly ProfilesViewModel profiles;
        private readonly bool isLibrary;

        // Decoding uses all processors, more at once would only take more memory
        private readonly SemaphoreSlim loading = new(2);
        private readonly List<VideoViewModel> waiting = [];
        private VideoViewModel? running;
        private CancellationTokenSource? cancellation;
        private CancellationTokenSource? soundCancellation;
        private VideoViewModel[] videos = [];

        private readonly SoundPlayer player = new();
        private readonly PlaybackClock clock;
        private readonly DispatcherTimer timer;
        private TimeSpan playStart;

        // Not loaded with the collection: only the opened one, the ones that are analyzed, and results that could not be saved
        private VideoViewModel[] others = [];

        /// <summary>The ones of the collection, they are all loaded. Empty for a library</summary>
        public IReadOnlyList<VideoViewModel> Videos => videos;

        /// <summary>null if the opened file is not a video</summary>
        public VideoViewModel? Selected { get; private set; }
        public bool IsAnalyzing => running is not null;

        /// <summary>The selected video is playing</summary>
        public bool IsPlaying => timer.IsEnabled;

        /// <summary>Why nothing is audible, null without problems</summary>
        public string? PlayError => player.Error;

        public event Action? SelectionChanged;

        /// <summary><see cref="Videos"/> changed</summary>
        public event Action? VideosChanged;

        /// <summary>The playhead of the selected video moved</summary>
        public event Action? PositionChanged;

        /// <summary>Another moment of the selected video is shown. While it is playing this happens more often than <see cref="PositionChanged"/></summary>
        public event Action? TimeChanged;

        /// <summary><see cref="IsPlaying"/> or <see cref="PlayError"/> changed</summary>
        public event Action? PlaybackChanged;

        /// <summary>Anything else about a video changed</summary>
        public event Action<VideoViewModel>? VideoChanged;

        /// <summary>More of the sound of the selected video was loaded</summary>
        public event Action? SoundChanged;

        /// <param name="isLibrary">The collection can have thousands of videos. They are only loaded while they are opened or analyzed, see <see cref="Analyze(string)"/></param>
        public VideosViewModel(FilesViewModel files, ProfilesViewModel profiles, bool isLibrary = false)
        {
            (this.files, this.profiles, this.isLibrary) = (files, profiles, isLibrary);
            clock = new(player);
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Input, (_, _) => Advance());
            timer.Stop();
            player.ErrorChanged += () => PlaybackChanged?.Invoke();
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

            videos = isLibrary ? [] : files.CollectionFiles.Where(x => x.Kind == FileKind.Video).Select(Get).ToArray();
            var selected = files.Opened is { Kind: FileKind.Video } opened
                ? videos.FirstOrDefault(x => FilesViewModel.PathComparer.Equals(x.Path, opened.Path)) ?? Get(opened) : null;
            others = old.Append(selected).OfType<VideoViewModel>().Distinct().Except(videos)
                .Where(x => x == selected || (x.State != AnalysisState.None || x.AnalysisError is not null || x.IsAnalysisUnsaved) && !oldVideos.Contains(x)).ToArray();

            var known = videos.Concat(others).ToArray();
            foreach (var video in old.Except(known)) Cancel(video);
            var isSelectionChanged = Selected != selected;
            Selected = selected;
            if (isSelectionChanged)
            {
                Stop();
                player.ClearError();
                SelectionChanged?.Invoke();
                LoadSound();
            }
            foreach (var video in videos.Append(selected).OfType<VideoViewModel>()) RequestLoading(video);
            VideosChanged?.Invoke();
        }

        public void GoTo(int position)
        {
            if (Selected is null) return;
            GoTo(ToTime(Math.Clamp(position, 0, Selected.Length - 1)));
        }

        /// <summary>Also between two positions, for example to a marker that was added while the video was playing.</summary>
        public void GoTo(TimeSpan time)
        {
            if (Selected is null) return;
            var last = ToTime(Selected.Length - 1);
            time = time < TimeSpan.Zero ? TimeSpan.Zero : time < (Selected.Info?.Duration ?? last) ? time : last;
            if (IsPlaying) Play(time);
            else Show(time);
        }

        #region Playback

        public void TogglePlaying()
        {
            if (IsPlaying) Stop();
            else if (Selected is { Info: not null, Error: null } video) Play(video.Position >= video.Length - 1 ? TimeSpan.Zero : video.Time);
        }

        /// <summary>The playhead stays where it is.</summary>
        public void Stop()
        {
            if (!IsPlaying) return;
            timer.Stop();
            player.Stop();
            // The values at the exact moment are shown now
            PositionChanged?.Invoke();
            PlaybackChanged?.Invoke();
        }

        private void Show(TimeSpan time)
        {
            var video = Selected!;
            if (time == video.Time) return;
            var position = video.Position;
            video.Time = time;
            TimeChanged?.Invoke();
            if (position != video.Position) PositionChanged?.Invoke();
        }

        private void Play(TimeSpan time)
        {
            var video = Selected!;
            playStart = time;
            Show(time);
            clock.Restart();
            player.Start([new AudioClip(video.Path) { Length = ToSamples(video.Info!.Duration) }], ToSamples(time), null);
            var isStarted = !IsPlaying;
            timer.Start();
            if (isStarted) PlaybackChanged?.Invoke();
        }

        private static TimeSpan ToTime(int position) => TimeSpan.FromTicks(position * TimeSpan.TicksPerSecond / VideoViewModel.PositionsPerSecond);
        private static long ToSamples(TimeSpan time) => (long)(time.TotalSeconds * AudioMixer.SampleRate);

        private void Advance()
        {
            if (clock.GetTime() is not TimeSpan elapsed) return;
            var time = playStart + elapsed;
            if (time < Selected!.Info!.Duration)
            {
                Show(time);
                return;
            }
            // Exactly at the end there is no picture anymore
            var last = ToTime(Selected.Length - 1);
            if (Selected.Time < last) Show(last);
            Stop();
        }

        #endregion

        #region Loading

        // The ones that wait for their analysis are loaded when it begins. Otherwise an opened one would have to wait for hundreds of others
        private void RequestLoading(VideoViewModel video)
        {
            if (video.IsLoadingRequested) return;
            video.IsLoadingRequested = true;
            video.Loading = Load(video);
        }

        /// <summary>Loads the opened video and its analysis again. Another program can have changed or completed them.</summary>
        public async void Reload()
        {
            if (Selected is not VideoViewModel video) return;
            var state = await Task.Run(() => GetFileState(video.Path));
            if (video != Selected || video.State != AnalysisState.None || !video.Loading.IsCompleted) return;
            if (state == video.FileState)
            {
                if (video.Error is null && video.IsAnalysisUnsaved) return;
            }
            else
            {
                Stop();
                video.Waveform = null;
                // It belongs to the old file
                video.SetAnalysis(null, []);
                video.IsAnalysisUnsaved = false;
            }
            LoadAgain(video);
        }

        // Equal if the file did not change
        private static (long, DateTime) GetFileState(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc) : default;
        }

        private void LoadAgain(VideoViewModel video)
        {
            (video.Error, video.AnalysisError, video.IsLoadingRequested) = (null, null, false);
            if (video != Selected) return;
            RequestLoading(video);
            LoadSound();
        }

        private async Task Load(VideoViewModel video)
        {
            await loading.WaitAsync();
            try
            {
                // Removed again in the meantime
                if (!videos.Contains(video) && !others.Contains(video)) return;

                video.FileState = await Task.Run(() => GetFileState(video.Path));
                (video.Info, video.Thumbnail) = await Task.Run(() =>
                {
                    var file = VideoFile.Open(video.Path);
                    return (new VideoInfo(file.Width, file.Height, file.FrameRate, file.Duration), Thumbnail.Create(file));
                });
                await LoadAnalysis(video);
                // It can have become shorter
                if (video.Position >= video.Length) MoveToEnd(video);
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

        private void MoveToEnd(VideoViewModel video)
        {
            var last = ToTime(video.Length - 1);
            if (video == Selected) Show(last);
            else video.Time = last;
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
                video.IsAnalysisUnsaved = false;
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

        /// <summary>For a video that does not have to be loaded yet.</summary>
        /// <returns>The video, even if it is already being analyzed</returns>
        public VideoViewModel Analyze(string path)
        {
            var video = videos.Concat(others).FirstOrDefault(x => FilesViewModel.PathComparer.Equals(x.Path, path));
            if (video is null)
            {
                video = new VideoViewModel(path);
                others = [.. others, video];
            }
            else if (video.Error is not null && video.State == AnalysisState.None) LoadAgain(video);
            Enqueue(video, false);
            return video;
        }

        /// <summary>Adds the sound to the analysis and keeps everything that was found in the pictures. Much faster.</summary>
        public void AnalyzeSound(VideoViewModel video) => Enqueue(video, video.Analysis is not null);

        private void Enqueue(VideoViewModel video, bool isOnlySound)
        {
            if (video.State != AnalysisState.None || video.Error is not null) return;
            video.IsOnlySound = isOnlySound;
            video.State = AnalysisState.Waiting;
            video.IsCanceled = false;
            video.AnalysisError = null;
            waiting.Add(video);
            VideoChanged?.Invoke(video);
            if (running is null) _ = AnalyzeWaiting();
        }

        public void AnalyzeAll()
        {
            foreach (var video in videos.Where(x => x.Loading.IsCompleted && x.Info is not null && x.Analysis is null)) Analyze(video);
        }

        public void Cancel(VideoViewModel video)
        {
            if (video == running) cancellation?.Cancel();
            if (!waiting.Remove(video)) return;
            video.IsCanceled = true;
            video.State = AnalysisState.None;
            VideoChanged?.Invoke(video);
            Forget(video);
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
                using (cancellation = new CancellationTokenSource()) await Analyze(video, cancellation.Token);
                cancellation = null;
                running = null;
                VideoChanged?.Invoke(video);
                Forget(video);
            }
        }

        // The analysis of a long video needs much memory, and a library can contain hundreds of them
        private void Forget(VideoViewModel video)
        {
            if (isLibrary && video != Selected && video.State == AnalysisState.None && video.AnalysisError is null && !video.IsAnalysisUnsaved) others = [.. others.Where(x => x != video)];
        }

        private async Task Analyze(VideoViewModel video, CancellationToken token)
        {
            video.State = AnalysisState.Running;
            video.Progress = 0;
            VideoChanged?.Invoke(video);
            // It would replace the new analysis with the old one
            RequestLoading(video);
            await video.Loading;
            if (video.Error is not null || token.IsCancellationRequested)
            {
                video.IsCanceled = video.Error is null;
                video.State = AnalysisState.None;
                return;
            }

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
                    // Everything about the sound is fast, and something of it is missing
                    var result = pictures is null ? VideoAnalyzer.Analyze(video.Path, GetAnalyzers(video.Path), progress, token)
                        : VideoAnalyzer.AnalyzeSound(pictures, video.Path, Analyzers.All, progress, token);
                    return (result, VideoViewModel.CreateTracks(result));
                });
                video.SetAnalysis(analysis, tracks);
                video.AnalysisError = await Task.Run(() => Save(analysis, video.Path));
                video.IsAnalysisUnsaved = video.AnalysisError is not null;
            }
            catch (OperationCanceledException)
            {
                video.IsCanceled = true;
            }
            catch (Exception e)
            {
                // Missing libraries are only the inner reason
                video.AnalysisError = "The analysis failed: " + e.GetBaseException().Message;
            }
            video.State = AnalysisState.None;
        }

        private AnalyzerInfo[] GetAnalyzers(string path)
        {
            var profile = profiles.Get(path);
            var analyzers = profile.GetAnalyzers().ToArray();
            // An empty analysis would replace the existing one
            return analyzers.Length > 0 ? analyzers : throw new InvalidDataException($"The profile {profile.Name} contains no analyzer that can be used");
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
