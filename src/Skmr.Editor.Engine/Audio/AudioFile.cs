using Skmr.Editor.Engine.Bitstreams.AAC;
using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Codecs.Decoders;
using Skmr.Editor.Engine.Containers;
using Skmr.Editor.Engine.Containers.Mkv;
using Skmr.Editor.Engine.Containers.Mp4;

namespace Skmr.Editor.Engine.Audio
{
    /// <summary>
    /// The encoded sound of the first audio track of an MP4 or Matroska file.
    /// Can be used by several <see cref="AudioReader"/> at the same time.
    /// </summary>
    public class AudioFile
    {
        private const string AacInMp4 = "mp4a";
        private const string AacInMatroska = "A_AAC";

        // Containers round the times, only larger differences are real gaps in the recording
        private static readonly TimeSpan gapTolerance = TimeSpan.FromMilliseconds(50);

        private static readonly FileCache<AudioFile> cache = new(path => new AudioFile(path));

        private readonly AudioSpecificConfig? config;
        private readonly Func<int, byte[]> read = _ => [];

        // First sample of every frame
        private readonly long[] positions = [];

        /// <summary>False for videos without sound</summary>
        public bool HasSound => positions.Length > 0;
        public int SampleRate => config?.SampleRate ?? 0;
        public int Channels => config?.Channels ?? 0;
        public TimeSpan Duration => HasSound ? TimeSpan.FromSeconds((positions[^1] + FrameSize) / (double)SampleRate) : TimeSpan.Zero;

        /// <summary>Samples per channel in every frame</summary>
        internal int FrameSize => config?.FrameSize ?? 0;
        internal int FrameCount => positions.Length;

        /// <summary>Opens a file, or returns the one that is still in use.</summary>
        /// <exception cref="NotSupportedException">The format or codec is not supported</exception>
        /// <exception cref="InvalidDataException">The file is damaged</exception>
        public static AudioFile Open(string path) => cache.Open(path);

        private AudioFile(string path)
        {
            var (times, read, config) = FileCache<AudioFile>.IsMatroska(path) ? OpenMatroska(path) : OpenMp4(path);
            if (times.Length == 0 || config is null) return;

            // Fails now instead of during the playback
            using var decoder = new AacDecoder(config);

            this.read = read;
            this.config = config;
            positions = GetPositions(times);
        }

        private static (TimeSpan[], Func<int, byte[]>, AudioSpecificConfig?) OpenMatroska(string path)
        {
            var reader = new MkvReader(path);
            try
            {
                var track = reader.Tracks.FirstOrDefault(x => x.Type == MkvTrackType.Audio);
                if (track is null)
                {
                    reader.Dispose();
                    return ([], _ => [], null);
                }
                if (track.CodecId != AacInMatroska) throw UnsupportedCodec(track.CodecId);

                var frames = reader.Frames.Where(x => x.Track == track).ToArray();
                var video = reader.Tracks.FirstOrDefault(x => x.Type == MkvTrackType.Video);
                var start = GetStart(reader.Frames.Where(x => x.Track == video).Select(x => x.Timestamp));
                return (Array.ConvertAll(frames, x => x.Timestamp - track.CodecDelay - start),
                    i => reader.ReadFrame(frames[i]), new AudioSpecificConfig(track.CodecPrivate));
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }

        private static (TimeSpan[], Func<int, byte[]>, AudioSpecificConfig?) OpenMp4(string path)
        {
            var reader = new Mp4Reader(path);
            try
            {
                var track = reader.Tracks.FirstOrDefault(x => x.IsAudio);
                if (track is null)
                {
                    reader.Dispose();
                    return ([], _ => [], null);
                }
                if (track.SampleEntry != AacInMp4 || track.Configuration.Length == 0) throw UnsupportedCodec(track.SampleEntry == AacInMp4 ? "MP3" : track.SampleEntry);

                var start = GetStart(reader.Tracks.FirstOrDefault(x => x.IsVideo)?.Frames.Select(x => x.Timestamp) ?? []);
                return (track.Frames.Select(x => x.Timestamp - start).ToArray(),
                    i => reader.ReadFrame(track.Frames[i]), new AudioSpecificConfig(track.Configuration));
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }

        // The time of a video is counted from its first picture
        private static TimeSpan GetStart(IEnumerable<TimeSpan> videoTimes) => videoTimes.DefaultIfEmpty(TimeSpan.Zero).Min();

        private static NotSupportedException UnsupportedCodec(string codec)
            => new($"The sound uses the codec {codec.Trim()}, only AAC is supported");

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

        internal IAudioDecoder CreateDecoder() => new AacDecoder(config!);

        internal byte[] ReadFrame(int index)
        {
            lock (read)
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
