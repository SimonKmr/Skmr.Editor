using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.Sound;
using System;
using System.Diagnostics;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>The playhead</summary>
    public class PlaybackViewModel
    {
        // Smaller differences are corrected gradually, because the sound device reports its position in steps
        private static readonly TimeSpan maximumDrift = TimeSpan.FromMilliseconds(60);
        private const double DriftCorrection = 0.05;

        private readonly DocumentViewModel document;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch stopwatch = new();
        private readonly SoundPlayer sound = new();
        private TimeSpan clockOffset;
        private TimeSpan shownTime;
        private int playStart;
        private int playFps;
        private int playLength;

        public int CurrentFrame { get; private set; }
        public bool IsPlaying => timer.IsEnabled;

        /// <summary>Why the sound is not or not completely audible, null without problems</summary>
        public string? SoundError => sound.Error;

        public event Action? IsPlayingChanged;
        public event Action? SoundErrorChanged;

        public PlaybackViewModel(DocumentViewModel document)
        {
            this.document = document;
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Input, (_, _) => Advance());
            timer.Stop();
            sound.ErrorChanged += () => SoundErrorChanged?.Invoke();

            document.CompositionOpened += () =>
            {
                if (IsPlaying) TogglePlaying();
                CurrentFrame = 0;
            };
            document.Changed += OnChanged;
        }

        public void GoTo(int frame)
        {
            frame = Math.Clamp(frame, 0, document.Project.Length - 1);
            if (IsPlaying) Play(frame);
            else Show(frame);
        }

        public void TogglePlaying()
        {
            if (IsPlaying) Stop();
            else Play(CurrentFrame >= document.Project.Length - 1 ? 0 : CurrentFrame);
            IsPlayingChanged?.Invoke();
        }

        private void Show(int frame)
        {
            if (frame == CurrentFrame) return;
            CurrentFrame = frame;
            document.Notify(Change.Frame);
        }

        private void Play(int frame)
        {
            playStart = frame;
            playFps = document.Project.Fps;
            playLength = document.Project.Length;
            Show(frame);

            clockOffset = shownTime = TimeSpan.Zero;
            stopwatch.Reset();
            sound.Start(document.Project, frame);
            timer.Start();
        }

        private void Stop()
        {
            timer.Stop();
            sound.Stop();
        }

        private void OnChanged(Change change)
        {
            CurrentFrame = Math.Min(CurrentFrame, document.Project.Length - 1);
            if (!IsPlaying || (change & (Change.Values | Change.Structure)) == 0) return;

            var isSameFormat = playFps == document.Project.Fps && playLength == document.Project.Length;
            if (!isSameFormat || !sound.TryUpdate(document.Project)) Play(CurrentFrame);
        }

        // Follows the clock and leaves out frames when drawing takes too long
        private void Advance()
        {
            // The picture waits for the sound
            if (sound.IsStarting) return;
            var position = sound.Position;
            if (!stopwatch.IsRunning)
            {
                if (position == TimeSpan.Zero) return;
                stopwatch.Start();
            }

            if (position is TimeSpan audible)
            {
                var drift = audible - (stopwatch.Elapsed + clockOffset);
                clockOffset += drift.Duration() > maximumDrift ? drift : drift * DriftCorrection;
            }

            // After an interruption of the sound the picture stops until both are at the same place again
            var time = stopwatch.Elapsed + clockOffset;
            if (time < shownTime) return;
            shownTime = time;
            Show((int)((playStart + (long)(time.TotalSeconds * playFps)) % playLength));
        }
    }
}
