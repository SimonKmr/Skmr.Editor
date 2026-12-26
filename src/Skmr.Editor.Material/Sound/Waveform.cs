using Skmr.Editor.Engine.Audio;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Skmr.Editor.Material.Sound
{
    /// <summary>The lowest and highest sample of every part of a sound. It can be shown while it is still being created.</summary>
    public class Waveform
    {
        public const int PartsPerSecond = 100;

        private const int PartLength = AudioMixer.SampleRate / PartsPerSecond;

        // Read at once, long enough to be fast and short enough to show the progress
        private const int PartsPerStep = 5 * PartsPerSecond;

        private readonly (float Low, float High)[] parts;
        private readonly ZoomLevels<Level> levels;

        public Waveform(TimeSpan duration)
        {
            parts = new (float, float)[(int)Math.Ceiling(duration.TotalSeconds * PartsPerSecond)];
            levels = new(parts.Length, i => new(parts[i].Low, parts[i].High, parts[i].Low, parts[i].High), Level.Combine);
        }

        public int Length => parts.Length;

        /// <summary>How many of the parts are already known</summary>
        public int Known => levels.Known;

        /// <summary>From 0 to 1</summary>
        public double Progress => Length == 0 ? 1 : Known / (double)Length;

        /// <summary>The loudest sample, 1 is the maximum of the format</summary>
        public float Peak { get; private set; }

        /// <summary>Decodes the whole file.</summary>
        /// <param name="progressed">Called on the same thread</param>
        public void Load(AudioFile file, Action progressed, CancellationToken token)
        {
            using var reader = new AudioReader(file);
            var samples = new float[PartsPerStep * PartLength * AudioMixer.Channels];
            while (Known < Length)
            {
                token.ThrowIfCancellationRequested();
                var completed = Known;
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
                levels.Extend(completed + count);
                progressed();
            }
        }

        /// <summary>All parts, only after <see cref="Load"/></summary>
        internal byte[] Save()
        {
            var values = new Half[2 * Length];
            for (int i = 0; i < Length; i++) (values[2 * i], values[2 * i + 1]) = ((Half)parts[i].Low, (Half)parts[i].High);
            return MemoryMarshal.AsBytes<Half>(values).ToArray();
        }

        /// <param name="data">From <see cref="Save"/></param>
        /// <returns>false if it belongs to another sound or is damaged, nothing is changed then</returns>
        internal bool TryRead(byte[] data)
        {
            var values = MemoryMarshal.Cast<byte, Half>(data);
            if (data.Length != 2 * Length * sizeof(ushort)) return false;
            foreach (var value in values)
            {
                if (!Half.IsFinite(value)) return false;
            }

            for (int i = 0; i < Length; i++)
            {
                var (low, high) = parts[i] = ((float)values[2 * i], (float)values[2 * i + 1]);
                Peak = Math.Max(Peak, Math.Max(-low, high));
            }
            levels.Extend(Length);
            return true;
        }

        /// <returns>The lowest and highest sample of several parts, silence for the ones that are not known yet</returns>
        public (float Low, float High) GetRange(int first, int end) => levels.Get(first, end) is { } x ? (Math.Min(0, x.Low), Math.Max(0, x.High)) : default;

        /// <returns>The average of the lowest and of the highest samples of several parts, which shows how loud they usually are</returns>
        public (float Low, float High) GetAverage(int first, int end)
        {
            (first, end) = (Math.Max(0, first), Math.Min(Known, end));
            return levels.Get(first, end) is { } x ? (x.LowSum / (end - first), x.HighSum / (end - first)) : default;
        }

        private readonly record struct Level(float Low, float High, float LowSum, float HighSum)
        {
            public static Level Combine(Level a, Level b) => new(Math.Min(a.Low, b.Low), Math.Max(a.High, b.High), a.LowSum + b.LowSum, a.HighSum + b.HighSum);
        }
    }
}
