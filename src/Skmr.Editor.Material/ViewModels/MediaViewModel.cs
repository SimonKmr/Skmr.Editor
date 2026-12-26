using Avalonia.Media.Imaging;
using SkiaSharp;
using Skmr.Editor.Data.Notes;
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
    /// <summary>What is shown of a video, sound or picture. Only <see cref="MediaViewModel"/> changes it.</summary>
    public class MediaFile(string path)
    {
        public string Path => path;
        public FileKind Kind { get; } = FileKinds.Get(path);

        /// <summary>null as long as it is loading, for pictures, and if the file can not be used</summary>
        public TimeSpan? Duration { get; internal set; }

        /// <summary>null as long as it is loading, and for sounds</summary>
        public Bitmap? Picture { get; internal set; }

        /// <summary>For sounds, and for videos after <see cref="MediaViewModel.LoadWaveform"/></summary>
        public Waveform? Waveform { get; internal set; }

        /// <summary>Why the file can not be used, null without problems</summary>
        public string? Error { get; internal set; }

        /// <summary>false as long as it is loading</summary>
        public bool HasSound => Sound is not null;

        internal VideoFile? Video { get; set; }
        internal AudioFile? Sound { get; set; }
        internal bool IsWaveformRequested { get; set; }

        /// <summary>Completed as soon as the length is known, or the reason why there is none</summary>
        public Task Opened => opened.Task;

        internal void SetOpened() => opened.TrySetResult();

        private readonly TaskCompletionSource opened = new();

        /// <summary>Small pictures at several times, in milliseconds</summary>
        internal Dictionary<long, Bitmap?> Frames { get; } = [];
    }

    /// <summary>
    /// Small pictures, waveforms and lengths of the files that are used. Everything is loaded in the background when it is needed the first time.
    /// </summary>
    public class MediaViewModel
    {
        private const int MaximumFrames = 600;
        private const int MaximumWaiting = 100;

        // Playing the video is more important. Long sounds must not delay the lengths and pictures of the other files.
        private readonly SemaphoreSlim opening = new(1);
        private readonly SemaphoreSlim pictures = new(1);
        private readonly SemaphoreSlim waveforms = new(1);
        private readonly Dictionary<string, MediaFile> files = new(FilesViewModel.PathComparer);
        private readonly List<(MediaFile File, long Time)> waiting = [];
        private readonly Queue<(MediaFile File, long Time)> loaded = [];
        private CancellationTokenSource cancellation = new();
        private bool isLoadingFrames;

        /// <summary>Something was loaded</summary>
        public event Action? Changed;

        /// <summary>Forgets everything, because files can have been changed by another program since they were read.</summary>
        public void Clear()
        {
            // A long sound would delay the ones that are needed next
            cancellation.Cancel();
            cancellation = new();
            files.Clear();
            waiting.Clear();
            loaded.Clear();
        }

        public MediaFile Get(string path)
        {
            if (files.TryGetValue(path, out var file)) return file;
            files.Add(path, file = new MediaFile(path));
            _ = Load(file);
            return file;
        }

        /// <summary>Tries it again with the files that could not be used, another program can have completed them.</summary>
        public void Retry()
        {
            foreach (var file in files.Values.Where(x => x.Error is not null).ToArray()) files.Remove(file.Path);
        }

        private bool IsUsed(MediaFile file) => files.GetValueOrDefault(file.Path) == file;

        private async Task Load(MediaFile file)
        {
            try
            {
                await Run(opening, async () =>
                {
                    if (!IsUsed(file)) return;
                    if (file.Kind == FileKind.Audio)
                    {
                        var sound = await Task.Run(() => AudioFile.Open(file.Path));
                        if (!sound.HasSound) throw new NotSupportedException("The file does not contain any sound");
                        file.Duration = sound.Duration;
                        file.Sound = sound;
                    }
                    else if (file.Kind == FileKind.Video)
                    {
                        file.Video = await Task.Run(() => VideoFile.Open(file.Path));
                        file.Sound = await Task.Run(() => OpenSound(file.Path));
                        file.Duration = file.Video.Duration;
                    }
                });
                file.SetOpened();
                Changed?.Invoke();

                if (file.Kind == FileKind.Audio) LoadWaveform(file);
                else await Run(pictures, async () =>
                {
                    if (IsUsed(file)) file.Picture = await Task.Run(() => file.Video is VideoFile video ? Thumbnail.Create(video) : LoadPicture(file.Path));
                });
            }
            catch (Exception e)
            {
                file.Error = e.Message;
            }
            file.SetOpened();
            Changed?.Invoke();
        }

        // Without a sound that can be read the video is still useful
        private static AudioFile? OpenSound(string path)
        {
            try
            {
                return AudioFile.Open(path) is { HasSound: true } sound ? sound : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Has to be called for videos when their waveform is needed, because it takes long. Nothing happens the second time.</summary>
        public async void LoadWaveform(MediaFile file)
        {
            if (file.IsWaveformRequested || file.Sound is not AudioFile sound) return;
            file.IsWaveformRequested = true;
            try
            {
                await Run(waveforms, () => LoadWaveform(file, sound));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                // The picture of a video can be used nevertheless
                if (file.Kind == FileKind.Audio) file.Error = e.Message;
            }
            Changed?.Invoke();
        }

        private async Task LoadWaveform(MediaFile file, AudioFile sound)
        {
            if (!IsUsed(file)) return;
            // Reported to this thread
            IProgress<int> progress = new Progress<int>(_ => Changed?.Invoke());
            var token = cancellation.Token;
            var waveform = file.Waveform = new Waveform(sound.Duration);
            await Task.Run(() => WaveformCache.Load(waveform, sound, file.Path, 0, () => progress.Report(0), token));
        }

        private static async Task Run(SemaphoreSlim semaphore, Func<Task> action)
        {
            await semaphore.WaitAsync();
            try
            {
                await action();
            }
            finally
            {
                semaphore.Release();
            }
        }

        private static Bitmap LoadPicture(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The file does not exist");
            using var image = SKImage.FromEncodedData(path) ?? throw new InvalidDataException("The picture can not be read");
            return Thumbnail.Create(image);
        }

        /// <param name="step">In milliseconds, the pictures are loaded with this distance</param>
        /// <returns>Another picture of the video until the right one is loaded, null if there is none yet</returns>
        public Bitmap? GetFrame(MediaFile file, long time, long step)
        {
            time = time / step * step;
            if (file.Frames.TryGetValue(time, out var picture)) return picture ?? file.Picture;
            if (file.Video is null) return null;

            // The ones that are visible now are loaded first
            waiting.Remove((file, time));
            waiting.Add((file, time));
            if (waiting.Count > MaximumWaiting) waiting.RemoveAt(0);
            if (!isLoadingFrames) _ = LoadFrames();
            return file.Picture;
        }

        // Shorter differences can not be seen in the small pictures
        private const long SegmentStep = 500;

        /// <returns>The beginning of the segment, see <see cref="GetFrame(MediaFile, long, long)"/></returns>
        public Bitmap? GetFrame(MediaFile file, TimeNote segment)
        {
            // Not the picture before a cut
            var time = (long)Math.Ceiling(segment.Start.TotalMilliseconds / SegmentStep) * SegmentStep;
            return GetFrame(file, time < segment.End?.TotalMilliseconds ? time : (long)segment.Start.TotalMilliseconds, time < segment.End?.TotalMilliseconds ? SegmentStep : 1);
        }

        private async Task LoadFrames()
        {
            isLoadingFrames = true;
            while (waiting.Count > 0)
            {
                var (file, time) = waiting[^1];
                waiting.RemoveAt(waiting.Count - 1);
                Bitmap? picture = null;
                try
                {
                    var video = file.Video!;
                    if (video.GetFrameIndex(TimeSpan.FromMilliseconds(time)) is int index) picture = await Task.Run(() => Thumbnail.CreateFrame(video, index));
                }
                catch (Exception)
                {
                    // The preview shows the reason
                }
                if (!IsUsed(file)) continue;

                file.Frames[time] = picture;
                loaded.Enqueue((file, time));
                if (loaded.Count > MaximumFrames && loaded.Dequeue() is var old) old.File.Frames.Remove(old.Time);
                Changed?.Invoke();
            }
            isLoadingFrames = false;
        }
    }
}
