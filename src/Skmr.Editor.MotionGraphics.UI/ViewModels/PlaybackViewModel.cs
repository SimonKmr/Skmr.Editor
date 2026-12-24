using Avalonia.Threading;
using System;
using System.Diagnostics;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>The playhead</summary>
    public class PlaybackViewModel
    {
        private readonly DocumentViewModel document;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch stopwatch = new();
        private int playStart;

        public int CurrentFrame { get; private set; }
        public bool IsPlaying => timer.IsEnabled;

        public event Action? IsPlayingChanged;

        public PlaybackViewModel(DocumentViewModel document)
        {
            this.document = document;
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Input, (_, _) => Advance());
            timer.Stop();

            document.Opened += () => CurrentFrame = 0;
            document.Changed += _ => CurrentFrame = Math.Min(CurrentFrame, document.Project.Length - 1);
        }

        public void GoTo(int frame)
        {
            frame = Math.Clamp(frame, 0, document.Project.Length - 1);
            if (frame == CurrentFrame) return;
            CurrentFrame = frame;
            document.Notify(Change.Frame);
        }

        public void TogglePlaying()
        {
            if (IsPlaying)
            {
                timer.Stop();
            }
            else
            {
                playStart = CurrentFrame >= document.Project.Length - 1 ? 0 : CurrentFrame;
                GoTo(playStart);
                stopwatch.Restart();
                timer.Start();
            }
            IsPlayingChanged?.Invoke();
        }

        // Follows the clock and leaves out frames when drawing takes too long
        private void Advance()
        {
            var frame = playStart + (int)(stopwatch.Elapsed.TotalSeconds * document.Project.Fps);
            GoTo(frame % document.Project.Length);
        }
    }
}
