using System;
using System.Diagnostics;

namespace Skmr.Editor.Material.Sound
{
    /// <summary>The time for a picture that belongs to a sound. It follows the sound, and still runs if there is none.</summary>
    /// <param name="sound">Has to be started directly after <see cref="Restart"/></param>
    public class PlaybackClock(SoundPlayer sound)
    {
        // Smaller differences are corrected gradually, because the sound device reports its position in steps
        private static readonly TimeSpan maximumDrift = TimeSpan.FromMilliseconds(60);
        private const double DriftCorrection = 0.05;

        private readonly Stopwatch stopwatch = new();
        private TimeSpan offset;
        private TimeSpan last;

        public void Restart()
        {
            offset = last = TimeSpan.Zero;
            stopwatch.Reset();
        }

        /// <summary>Has to be called regularly.</summary>
        /// <returns>Since the start, null if the picture has to wait</returns>
        public TimeSpan? GetTime()
        {
            // The picture waits for the sound
            if (sound.IsStarting) return null;
            var position = sound.Position;
            if (!stopwatch.IsRunning)
            {
                if (position == TimeSpan.Zero) return null;
                stopwatch.Start();
            }

            if (position is TimeSpan audible)
            {
                var drift = audible - (stopwatch.Elapsed + offset);
                offset += drift.Duration() > maximumDrift ? drift : drift * DriftCorrection;
            }

            // After an interruption of the sound the picture stops until both are at the same place again
            var time = stopwatch.Elapsed + offset;
            return time < last ? null : last = time;
        }
    }
}
