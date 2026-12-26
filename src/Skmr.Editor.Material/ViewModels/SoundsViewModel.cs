using Avalonia.Threading;
using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Sound;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.ViewModels
{
    /// <summary>Format of a sound</summary>
    public record SoundInfo(int SampleRate, int Channels, TimeSpan Duration);

    /// <summary>A sound file. Only <see cref="SoundsViewModel"/> changes it.</summary>
    public class SoundViewModel(string path)
    {
        /// <summary>Positions of the playhead per second</summary>
        public const int PositionsPerSecond = Sound.Waveform.PartsPerSecond;

        public string Path => path;

        /// <summary>null as long as it is loading, or if the sound can not be used</summary>
        public SoundInfo? Info { get; internal set; }
        public Waveform? Waveform { get; internal set; }

        /// <summary>Why the sound can not be used, null without problems</summary>
        public string? Error { get; internal set; }

        /// <summary>The playhead</summary>
        public int Position { get; internal set; }
        public TimeSpan Time => TimeSpan.FromSeconds(Position / (double)PositionsPerSecond);
        public int Length => Math.Max(1, Waveform?.Length ?? 0);
    }

    /// <summary>The opened sound</summary>
    public class SoundsViewModel
    {
        private readonly SoundPlayer player = new();
        private readonly Stopwatch stopwatch = new();
        private readonly DispatcherTimer timer;
        private CancellationTokenSource? cancellation;
        private int playStart;

        /// <summary>null if the opened file is not a sound</summary>
        public SoundViewModel? Selected { get; private set; }
        public bool IsPlaying => timer.IsEnabled;

        /// <summary>Why nothing is audible, null without problems</summary>
        public string? PlayError => OperatingSystem.IsWindows() ? player.Error : "Sound is only audible on Windows";

        public event Action? SelectionChanged;

        /// <summary>The playhead moved</summary>
        public event Action? PositionChanged;

        /// <summary>Anything else about the sound or its playback changed</summary>
        public event Action? Changed;

        public SoundsViewModel(FilesViewModel files)
        {
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => Advance());
            timer.Stop();
            player.ErrorChanged += () => Changed?.Invoke();
            files.OpenedChanged += () =>
            {
                Stop();
                player.ClearError();
                cancellation?.Cancel();
                Selected = files.Opened is { Kind: FileKind.Audio } file ? new SoundViewModel(file.Path) : null;
                SelectionChanged?.Invoke();
                if (Selected is not null) _ = Load(Selected, (cancellation = new CancellationTokenSource()).Token);
            };
        }

        private async Task Load(SoundViewModel sound, CancellationToken token)
        {
            // Reported to this thread
            var progress = new Progress<int>(_ =>
            {
                if (sound == Selected) Changed?.Invoke();
            });
            try
            {
                var file = await Task.Run(() => AudioFile.Open(sound.Path), token);
                if (!file.HasSound) throw new NotSupportedException("The file does not contain any sound");
                var waveform = new Waveform(file.Duration);
                sound.Info = new SoundInfo(file.SampleRate, file.Channels, file.Duration);
                sound.Waveform = waveform;
                if (sound == Selected) Changed?.Invoke();
                await Task.Run(() => waveform.Load(file, () => ((IProgress<int>)progress).Report(0), token), token);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                sound.Error = e.Message;
            }
            if (sound == Selected) Changed?.Invoke();
        }

        public void GoTo(int position)
        {
            if (Selected is null) return;
            position = Math.Clamp(position, 0, Selected.Length - 1);
            if (IsPlaying) Play(position);
            else Show(position);
        }

        public void TogglePlaying()
        {
            if (IsPlaying) Stop();
            else if (Selected is { Info: not null, Error: null } sound) Play(sound.Position >= sound.Length - 1 ? 0 : sound.Position);
        }

        public void Stop()
        {
            if (!IsPlaying) return;
            timer.Stop();
            player.Stop();
            Changed?.Invoke();
        }

        private void Show(int position)
        {
            if (position == Selected!.Position) return;
            Selected.Position = position;
            PositionChanged?.Invoke();
        }

        private void Play(int position)
        {
            var sound = Selected!;
            playStart = position;
            Show(position);
            var clip = new AudioClip(sound.Path) { Length = (long)sound.Length * AudioMixer.SampleRate / SoundViewModel.PositionsPerSecond };
            player.Start([clip], (long)position * AudioMixer.SampleRate / SoundViewModel.PositionsPerSecond, null);
            stopwatch.Restart();
            timer.Start();
            Changed?.Invoke();
        }

        private void Advance()
        {
            if (player.IsStarting)
            {
                stopwatch.Restart();
                return;
            }
            // Without a device the time still runs
            var time = player.Position ?? stopwatch.Elapsed;
            var position = playStart + (int)(time.TotalSeconds * SoundViewModel.PositionsPerSecond);
            Show(Math.Min(position, Selected!.Length - 1));
            if (position >= Selected.Length) Stop();
        }
    }
}
