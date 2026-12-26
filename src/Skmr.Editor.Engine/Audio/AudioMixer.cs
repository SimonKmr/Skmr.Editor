namespace Skmr.Editor.Engine.Audio
{
    /// <summary>
    /// Mixes any number of clips. Must not be used by several threads at the same time.
    /// </summary>
    public class AudioMixer(IReadOnlyList<AudioClip> clips)
    {
        public const int SampleRate = 48000;
        public const int Channels = 2;

        private readonly HashSet<AudioClip> failedClips = [];
        private float[] buffer = [];

        public IReadOnlyList<AudioClip> Clips { get; } = clips;

        /// <summary>
        /// Receives problems with single clips, which are silent then. Without it they are thrown.
        /// </summary>
        public Action<AudioClip, Exception>? ClipFailed { get; init; }

        /// <summary>Opens the files of all clips.</summary>
        /// <returns>False if none of them has any sound</returns>
        public bool Prepare()
        {
            var hasSound = false;
            foreach (var clip in Clips)
            {
                Try(clip, () => hasSound |= AudioFile.Open(clip.Path, clip.Track).HasSound && clip.Reader is not null);
            }
            return hasSound;
        }

        /// <param name="position">In samples per channel</param>
        /// <param name="destination">Receives interleaved stereo samples between -1 and 1</param>
        public void Read(long position, Span<float> destination)
        {
            destination.Clear();
            if (buffer.Length < destination.Length) buffer = new float[destination.Length];

            var end = position + destination.Length / Channels;
            foreach (var clip in Clips)
            {
                var from = Math.Max(position, clip.Start);
                var to = Math.Min(end, clip.Start + clip.Length);
                if (from >= to || failedClips.Contains(clip)) continue;

                var count = (int)(to - from) * Channels;
                Try(clip, () => clip.Reader.Read(from - clip.Start + clip.SourceStart, buffer.AsSpan(0, count)));
                if (failedClips.Contains(clip)) continue;

                var target = destination.Slice((int)(from - position) * Channels, count);
                for (int i = 0; i < count; i += Channels)
                {
                    var volume = clip.GetVolume(from + i / Channels);
                    target[i] += buffer[i] * volume;
                    target[i + 1] += buffer[i + 1] * volume;
                }
            }

            foreach (ref var sample in destination) sample = Math.Clamp(sample, -1, 1);
        }

        private void Try(AudioClip clip, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e) when (ClipFailed is not null)
            {
                if (failedClips.Add(clip)) ClipFailed(clip, e);
            }
        }
    }
}
