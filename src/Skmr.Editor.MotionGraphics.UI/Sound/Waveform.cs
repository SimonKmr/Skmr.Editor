using Skmr.Editor.Engine.Audio;
using System;
using System.Threading;

namespace Skmr.Editor.MotionGraphics.UI.Sound
{
    /// <summary>The lowest and highest sample of every part of a sound. It can be shown while it is still being created.</summary>
    public class Waveform(TimeSpan duration)
    {
        public const int PartsPerSecond = 100;

        private const int PartLength = AudioMixer.SampleRate / PartsPerSecond;

        // Read at once, long enough to be fast and short enough to show the progress
        private const int PartsPerStep = 5 * PartsPerSecond;

        private readonly (float Low, float High)[] parts = new (float, float)[(int)Math.Ceiling(duration.TotalSeconds * PartsPerSecond)];
        private volatile int completed;

        public int Length => parts.Length;

        /// <summary>From 0 to 1</summary>
        public double Progress => Length == 0 ? 1 : completed / (double)Length;

        /// <summary>The loudest sample, 1 is the maximum of the format</summary>
        public float Peak { get; private set; }

        /// <summary>Decodes the whole file.</summary>
        /// <param name="progressed">Called on the same thread</param>
        public void Load(AudioFile file, Action progressed, CancellationToken token)
        {
            using var reader = new AudioReader(file);
            var samples = new float[PartsPerStep * PartLength * AudioMixer.Channels];
            while (completed < Length)
            {
                token.ThrowIfCancellationRequested();
                reader.Read((long)completed * PartLength, samples);
                var count = Math.Min(PartsPerStep, Length - completed);
                for (int i = 0; i < count; i++)
                {
                    var (low, high) = (0f, 0f);
                    foreach (var sample in samples.AsSpan(i * PartLength * AudioMixer.Channels, PartLength * AudioMixer.Channels))
                    {
                        low = Math.Min(low, sample);
                        high = Math.Max(high, sample);
                    }
                    parts[completed + i] = (low, high);
                    Peak = Math.Max(Peak, Math.Max(-low, high));
                }
                completed += count;
                progressed();
            }
        }

        /// <returns>The lowest and highest sample of several parts, silence for the ones that are not known yet</returns>
        public (float Low, float High) GetRange(int first, int end)
        {
            var result = (Low: 0f, High: 0f);
            first = Math.Max(0, first);
            end = Math.Min(completed, end);
            for (int i = first; i < end; i++) result = (Math.Min(result.Low, parts[i].Low), Math.Max(result.High, parts[i].High));
            return result;
        }
    }
}
