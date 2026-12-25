using Avalonia.Media.Imaging;
using SkiaSharp;
using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Engine.Video;
using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.Sound;
using Skmr.Editor.MotionGraphics.UI.Videos;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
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

        /// <summary>Only for sounds</summary>
        public Waveform? Waveform { get; internal set; }

        /// <summary>Why the file can not be used, null without problems</summary>
        public string? Error { get; internal set; }

        internal VideoFile? Video { get; set; }

        /// <summary>Small pictures at several times, in milliseconds</summary>
        internal Dictionary<long, Bitmap?> Frames { get; } = [];
    }

    /// <summary>
    /// Small pictures, waveforms and lengths of the files that are used in the video. Everything is loaded in the background when it is needed the first time.
    /// </summary>
    public class MediaViewModel
    {
        private const int MaximumFrames = 600;
        private const int MaximumWaiting = 100;

        // Playing the video is more important
        private readonly SemaphoreSlim loading = new(1);
        private readonly Dictionary<string, MediaFile> files = new(FilesViewModel.PathComparer);
        private readonly List<(MediaFile File, long Time)> waiting = [];
        private readonly Queue<(MediaFile File, long Time)> loaded = [];
        private bool isLoadingFrames;

        /// <summary>Something was loaded</summary>
        public event Action? Changed;

        // Files can have been changed by another program since they were read
        public MediaViewModel(DocumentViewModel document) => document.Opened += () =>
        {
            files.Clear();
            waiting.Clear();
            loaded.Clear();
        };

        public MediaFile Get(string path)
        {
            if (files.TryGetValue(path, out var file)) return file;
            files.Add(path, file = new MediaFile(path));
            _ = Load(file);
            return file;
        }

        private bool IsUsed(MediaFile file) => files.GetValueOrDefault(file.Path) == file;

        private async Task Load(MediaFile file)
        {
            // Reported to this thread
            var progress = new Progress<int>(_ => Changed?.Invoke());
            await loading.WaitAsync();
            try
            {
                if (!IsUsed(file)) return;
                switch (file.Kind)
                {
                    case FileKind.Audio:
                        var sound = await Task.Run(() => AudioFile.Open(file.Path));
                        if (!sound.HasSound) throw new NotSupportedException("The file does not contain any sound");
                        file.Duration = sound.Duration;
                        var waveform = file.Waveform = new Waveform(sound.Duration);
                        Changed?.Invoke();
                        await Task.Run(() => waveform.Load(sound, () => ((IProgress<int>)progress).Report(0), CancellationToken.None));
                        break;
                    case FileKind.Picture:
                        file.Picture = await Task.Run(() => LoadPicture(file.Path));
                        break;
                    default:
                        file.Video = await Task.Run(() => VideoFile.Open(file.Path));
                        file.Duration = file.Video.Duration;
                        Changed?.Invoke();
                        file.Picture = await Task.Run(() => Thumbnail.Create(file.Video));
                        break;
                }
            }
            catch (Exception e)
            {
                file.Error = e.Message;
            }
            finally
            {
                loading.Release();
            }
            Changed?.Invoke();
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
                    if (video.GetFrameIndex(TimeSpan.FromMilliseconds(time)) is int index) picture = await Task.Run(() => Thumbnail.Create(video, index));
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
