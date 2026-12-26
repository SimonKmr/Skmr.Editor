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

        // Wireless devices can take long to start
        private static readonly TimeSpan maximumStart = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan maximumInterruption = TimeSpan.FromSeconds(1);

        private readonly Stopwatch stopwatch = new();

        // Since the sound continued
        private readonly Stopwatch interruption = new();
        private TimeSpan lastPosition;
        private TimeSpan offset;
        private TimeSpan last;

        public void Restart()
        {
            offset = last = lastPosition = TimeSpan.Zero;
            stopwatch.Reset();
            interruption.Reset();
        }

        /// <summary>Has to be called regularly.</summary>
        /// <returns>Since the start, null if the picture has to wait</returns>
        public TimeSpan? GetTime()
        {
            // The picture waits for the sound
            if (sound.IsStarting) return null;
            var position = GetSoundPosition();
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

        private TimeSpan? GetSoundPosition()
        {
            if (sound.Position is not TimeSpan position) return null;
            if (position > lastPosition || !interruption.IsRunning || sound.IsMixing)
            {
                lastPosition = position;
                interruption.Restart();
            }
            else if (interruption.Elapsed > (lastPosition == TimeSpan.Zero ? maximumStart : maximumInterruption))
            {
                // For example the headphones were unplugged. The picture continues where it is
                sound.GiveUp();
                offset = last - stopwatch.Elapsed;
                return null;
            }
            return position;
        }
    }
}
