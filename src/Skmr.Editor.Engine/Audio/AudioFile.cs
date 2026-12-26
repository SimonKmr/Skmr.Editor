using Skmr.Editor.Engine.Bitstreams.AAC;
using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Codecs.Decoders;
using Skmr.Editor.Engine.Containers.Wav;

namespace Skmr.Editor.Engine.Audio
{
    /// <summary>
    /// The sound of a WAV file, or the encoded sound of one track of an MP4 or Matroska file.
    /// Can be used by several <see cref="AudioReader"/> at the same time.
    /// </summary>
    public class AudioFile
    {
        // Samples per channel that are read at once from files without frames
        private const int PcmFrameSize = 1024;

        // Containers round the times, only larger differences are real gaps in the recording
        private static readonly TimeSpan gapTolerance = TimeSpan.FromMilliseconds(50);

        private readonly object source = new();
        private readonly Func<int, byte[]> read = _ => [];
        private readonly Func<IAudioDecoder>? createDecoder;

        // First sample of every frame
        private readonly long[] positions = [];

        /// <summary>False for videos without sound</summary>
        public bool HasSound => positions.Length > 0;
        public int SampleRate { get; }
        public int Channels { get; }
        public TimeSpan Duration { get; }

        /// <summary>Samples per channel in every frame</summary>
        internal int FrameSize { get; }
        internal int FrameCount => positions.Length;

        /// <summary>All sounds of a file, also the ones that can not be read. Empty for videos without sound</summary>
        /// <inheritdoc cref="Open"/>
        public static IReadOnlyList<AudioTrackInfo> GetTracks(string path) => AudioSource.Open(path).Tracks;

        /// <summary>Opens a file, or returns the one that is still in use.</summary>
        /// <param name="track">Index in <see cref="GetTracks"/></param>
        /// <returns>Without any sound if there is no such track</returns>
        /// <exception cref="NotSupportedException">The format or codec is not supported</exception>
        /// <exception cref="InvalidDataException">The file is damaged</exception>
        public static AudioFile Open(string path, int track = 0) => AudioSource.Open(path).GetTrack(track);

        /// <summary>Without any sound</summary>
        internal AudioFile() { }

        internal AudioFile(AudioSource source, WavReader wav)
        {
            this.source = source;
            read = i => wav.ReadSamples((long)i * PcmFrameSize, PcmFrameSize);
            createDecoder = () => new PcmDecoder(wav.SampleRate, wav.Channels, wav.BitsPerSample, wav.SampleFormat, PcmFrameSize);
            (SampleRate, Channels, FrameSize) = (wav.SampleRate, wav.Channels, PcmFrameSize);
            positions = new long[(wav.Length + PcmFrameSize - 1) / PcmFrameSize];
            for (int i = 0; i < positions.Length; i++) positions[i] = (long)i * PcmFrameSize;
            Duration = TimeSpan.FromSeconds(wav.Length / (double)SampleRate);
        }

        /// <param name="source">Reads only one frame at a time for all of its tracks</param>
        internal AudioFile(AudioSource source, TimeSpan[] times, Func<int, byte[]> readFrame, AudioSpecificConfig config)
        {
            if (times.Length == 0) return;

            // Fails now instead of during the playback
            createDecoder = () => new AacDecoder(config);
            using var decoder = createDecoder();

            this.source = source;
            read = readFrame;
            (SampleRate, Channels, FrameSize) = (config.SampleRate, config.Channels, config.FrameSize);
            positions = GetPositions(times);
            Duration = TimeSpan.FromSeconds((positions[^1] + FrameSize) / (double)SampleRate);
        }

        private long[] GetPositions(TimeSpan[] times)
        {
            var result = new long[times.Length];
            var tolerance = (long)(gapTolerance.TotalSeconds * SampleRate);
            for (int i = 0; i < result.Length; i++)
            {
                var position = (long)Math.Round(times[i].TotalSeconds * SampleRate);
                var expected = i == 0 ? position : result[i - 1] + FrameSize;
                result[i] = position > expected + tolerance ? position : expected;
            }
            return result;
        }

        /// <returns>The frame that contains the sample or the last one before it, -1 before the beginning</returns>
        internal int GetFrameIndex(long position)
        {
            var index = Array.BinarySearch(positions, position);
            return index >= 0 ? index : ~index - 1;
        }

        internal long GetPosition(int index) => positions[index];

        internal IAudioDecoder CreateDecoder() => createDecoder!();

        internal byte[] ReadFrame(int index)
        {
            lock (source)
            {
                try
                {
                    return read(index);
                }
                catch (EndOfStreamException e)
                {
                    throw new InvalidDataException("The file is incomplete", e);
                }
            }
        }
    }
}
