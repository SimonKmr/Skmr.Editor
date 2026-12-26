using Skmr.Editor.Engine.Codecs;

namespace Skmr.Editor.Engine.Audio
{
    /// <summary>
    /// Supplies any part of the sound of a file, converted to the format of the <see cref="AudioMixer"/>.
    /// Consecutive parts are the fastest.
    /// </summary>
    public class AudioReader(AudioFile file) : IDisposable
    {
        private const int Channels = AudioMixer.Channels;

        // Enough for the overlap that the conversion of the sample rate needs
        private const int CachedFrames = 4;

        // Then it is not damaged, but the whole file needs something that is not supported
        private const int MaximumFailures = 20;

        private readonly Resampler? resampler = file.HasSound && file.SampleRate != AudioMixer.SampleRate
            ? new Resampler(file.SampleRate, AudioMixer.SampleRate) : null;
        private readonly LinkedList<(int Index, float[] Samples)> cache = new();
        private IAudioDecoder? decoder;
        private int nextIndex;

        // Frames that failed without a single one that could be decoded
        private int failures;
        private float[] source = [];

        /// <param name="track">Index in <see cref="AudioFile.GetTracks"/></param>
        public AudioReader(string path, int track = 0) : this(AudioFile.Open(path, track))
        {
        }

        /// <summary>
        /// Fills the buffer with interleaved stereo samples, silence before the beginning and after the end.
        /// </summary>
        /// <param name="position">In samples per channel with <see cref="AudioMixer.SampleRate"/></param>
        public void Read(long position, Span<float> destination)
        {
            if (!file.HasSound)
            {
                destination.Clear();
            }
            else if (resampler is null)
            {
                ReadSource(position, destination);
            }
            else
            {
                var (start, count) = resampler.GetSourceRange(position, destination.Length / Channels);
                if (source.Length < count * Channels) source = new float[count * Channels];

                var input = source.AsSpan(0, count * Channels);
                ReadSource(start, input);
                resampler.Convert(input, start, position, destination, Channels);
            }
        }

        // With the sample rate of the file
        private void ReadSource(long position, Span<float> destination)
        {
            destination.Clear();
            var end = position + destination.Length / Channels;

            for (int i = Math.Max(0, file.GetFrameIndex(position)); i < file.FrameCount; i++)
            {
                var frameStart = file.GetPosition(i);
                if (frameStart >= end) break;

                var from = Math.Max(position, frameStart);
                var to = Math.Min(end, frameStart + file.FrameSize);
                if (from >= to) continue;

                GetFrame(i).AsSpan((int)(from - frameStart) * Channels, (int)(to - from) * Channels)
                    .CopyTo(destination[((int)(from - position) * Channels)..]);
            }
        }

        private float[] GetFrame(int index)
        {
            foreach (var frame in cache)
            {
                if (frame.Index == index) return frame.Samples;
            }

            if (decoder is null || index != nextIndex)
            {
                decoder?.Dispose();
                decoder = file.CreateDecoder();

                // Every frame overlaps with the previous one
                if (index > 0) Decode(index - 1);
            }

            var samples = Decode(index);
            nextIndex = index + 1;
            cache.AddLast((index, samples));
            if (cache.Count > CachedFrames) cache.RemoveFirst();
            return samples;
        }

        private float[] Decode(int index)
        {
            var result = new float[file.FrameSize * Channels];
            try
            {
                if (decoder!.TryDecode(file.ReadFrame(index), out var samples))
                {
                    ToStereo(samples!, file.Channels, result);
                    failures = int.MinValue;
                }
            }
            // Damaged data can look like a part of the format that is not supported
            catch (Exception e) when (e is InvalidDataException || e is NotSupportedException && ++failures < MaximumFailures)
            {
                // A damaged frame is silent, the next ones can still be fine
            }
            return result;
        }

        private static void ToStereo(float[] samples, int channels, float[] result)
        {
            // ITU-R BS.775, reduced so that it can not be louder than the original channels
            const float side = 0.7071f, scale = 1 / (1 + 2 * side);

            for (int i = 0, j = 0; j < result.Length; i += channels, j += Channels)
            {
                if (channels == 1)
                {
                    result[j] = result[j + 1] = samples[i];
                }
                else if (channels == 2)
                {
                    result[j] = samples[i];
                    result[j + 1] = samples[i + 1];
                }
                else
                {
                    // L, R, C, then LFE only with 5.1 and at the end the surround channels
                    var center = side * samples[i + 2];
                    var surroundLeft = channels >= 5 ? samples[i + channels - 2] : channels == 4 ? samples[i + 3] : 0;
                    var surroundRight = channels >= 4 ? samples[i + channels - 1] : 0;
                    result[j] = scale * (samples[i] + center + side * surroundLeft);
                    result[j + 1] = scale * (samples[i + 1] + center + side * surroundRight);
                }
            }
        }

        public void Dispose()
        {
            decoder?.Dispose();
            decoder = null;
            GC.SuppressFinalize(this);
        }
    }
}
