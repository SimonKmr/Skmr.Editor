using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Codecs.Decoders;
using Skmr.Editor.Engine.Containers;
using Skmr.Editor.Engine.Containers.Mkv;
using Skmr.Editor.Engine.Containers.Mp4;

namespace Skmr.Editor.Engine.Video
{
    /// <summary>
    /// The encoded frames of the first video track of an MP4 or Matroska file.
    /// Can be used by several <see cref="VideoReader"/> at the same time.
    /// </summary>
    public class VideoFile
    {
        // To find out the format of the video, frames before the first complete one can be damaged or empty
        private const int CheckedFrames = 5;

        /// <summary>Matroska rounds the times to milliseconds</summary>
        internal static readonly TimeSpan TimeTolerance = TimeSpan.FromMilliseconds(1);

        private readonly record struct EncodedFrame(TimeSpan Timestamp, bool IsKeyFrame);

        private static readonly FileCache<VideoFile> cache = new(path => new VideoFile(path));

        private readonly EncodedFrame[] frames;
        private readonly Func<int, byte[]> read;
        private readonly VideoConfiguration configuration;

        // Index in the order of decoding for every displayed frame, and the other way round
        private readonly int[] decodingIndices;
        private readonly int[] displayIndices;
        private readonly TimeSpan[] timestamps;

        // Whether decoding can start at this frame, null as long as it was not checked
        private readonly bool?[] isEntryPoint;

        // Readers that were used last are at the end
        private const int MaximumIdleReaders = 3;
        private readonly List<VideoReader> idleReaders = [];

        /// <summary>Of the displayed picture, after <see cref="Rotation"/></summary>
        public int Width => Rotation % 180 == 0 ? configuration.Width : configuration.Height;
        public int Height => Rotation % 180 == 0 ? configuration.Height : configuration.Width;

        /// <summary>How far the stored pictures are turned clockwise, in degrees. Pictures of this class are already turned.</summary>
        public int Rotation { get; }
        public ColorFormat ColorFormat => configuration.ColorFormat;
        public int FrameCount => frames.Length;

        /// <summary>Average number of frames per second</summary>
        public double FrameRate { get; }
        public TimeSpan Duration { get; }

        /// <summary>Opens a file, or returns the one that is still in use.</summary>
        /// <exception cref="NotSupportedException">The format or codec is not supported</exception>
        /// <exception cref="InvalidDataException">The file is damaged</exception>
        public static VideoFile Open(string path) => cache.Open(path);

        private VideoFile(string path)
        {
            (frames, read, configuration, Rotation) = FileCache<VideoFile>.IsMatroska(path) ? OpenMatroska(path) : OpenMp4(path);
            if (frames.Length == 0) throw new InvalidDataException("The video does not contain any frames");

            decodingIndices = Enumerable.Range(0, frames.Length).OrderBy(i => frames[i].Timestamp).ToArray();
            displayIndices = new int[frames.Length];
            for (int i = 0; i < frames.Length; i++) displayIndices[decodingIndices[i]] = i;

            isEntryPoint = new bool?[frames.Length];

            var first = frames[decodingIndices[0]].Timestamp;
            timestamps = Array.ConvertAll(decodingIndices, i => frames[i].Timestamp - first);

            FrameRate = frames.Length > 1 && timestamps[^1] > TimeSpan.Zero ? (frames.Length - 1) / timestamps[^1].TotalSeconds : 1;
            Duration = timestamps[^1] + TimeSpan.FromSeconds(1 / FrameRate);
        }

        private static (EncodedFrame[], Func<int, byte[]>, VideoConfiguration, int) OpenMatroska(string path)
        {
            var reader = new MkvReader(path);
            try
            {
                var track = reader.Tracks.FirstOrDefault(x => x.Type == MkvTrackType.Video) ?? throw NoVideo();
                var source = reader.Frames.Where(x => x.Track == track).ToArray();
                return (Array.ConvertAll(source, x => new EncodedFrame(x.Timestamp, x.IsKeyFrame)),
                    i => reader.ReadFrame(source[i]), CreateConfiguration(track.CodecId, track.CodecPrivate, source.Take(CheckedFrames).Select(reader.ReadFrame)), 0);
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }

        private static (EncodedFrame[], Func<int, byte[]>, VideoConfiguration, int) OpenMp4(string path)
        {
            var reader = new Mp4Reader(path);
            try
            {
                var track = reader.Tracks.FirstOrDefault(x => x.IsVideo) ?? throw NoVideo();
                return (track.Frames.Select(x => new EncodedFrame(x.Timestamp, x.IsKeyFrame)).ToArray(),
                    i => reader.ReadFrame(track.Frames[i]), CreateConfiguration(track.SampleEntry, track.Configuration, track.Frames.Take(CheckedFrames).Select(reader.ReadFrame)), track.Rotation);
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }

        private static InvalidDataException NoVideo() => new("The file does not contain a video");

        /// <param name="codec">The name in MP4 or Matroska files</param>
        private static VideoConfiguration CreateConfiguration(string codec, byte[] data, IEnumerable<byte[]> frames) => codec switch
        {
            "avc1" or "avc3" or "V_MPEG4/ISO/AVC" => new H264Configuration(data),
            "hvc1" or "hev1" or "V_MPEGH/ISO/HEVC" => new CodexConfiguration(CodexCodec.Hevc, data, frames),
            "vp08" or "V_VP8" => new CodexConfiguration(CodexCodec.Vp8, data, frames),
            "vp09" or "V_VP9" => new CodexConfiguration(CodexCodec.Vp9, data, frames),
            _ => throw new NotSupportedException($"The video uses the codec {codec.Trim()}, only H.264, H.265, VP8 and VP9 are supported"),
        };

        /// <returns>The frame that is visible at this time, null before the start and after the end</returns>
        public int? GetFrameIndex(TimeSpan time)
        {
            var tolerance = TimeSpan.FromMilliseconds(Math.Min(TimeTolerance.TotalMilliseconds, 250 / FrameRate));
            time += tolerance;
            if (time < TimeSpan.Zero || time >= Duration + tolerance) return null;

            var index = Array.BinarySearch(timestamps, time);
            return Math.Max(0, index >= 0 ? index : ~index - 1);
        }

        /// <summary>When the frame is displayed, from the beginning of the video</summary>
        public TimeSpan GetTime(int index) => timestamps[index];

        internal int GetDisplayIndex(int decodingIndex) => displayIndices[decodingIndex];

        /// <summary>The frame at which decoding has to start to get the displayed one</summary>
        internal int GetStart(int displayIndex)
        {
            for (int i = decodingIndices[displayIndex]; i > 0; i--)
            {
                // Frames after a key frame can be displayed before it, they need the previous one
                if (frames[i].IsKeyFrame && displayIndices[i] <= displayIndex && IsEntryPoint(i)) return i;
            }
            return 0;
        }

        // Containers also mark other frames as key frames (open GOP), but not every decoder can start there
        private bool IsEntryPoint(int decodingIndex)
        {
            return isEntryPoint[decodingIndex] ??= configuration.IsEntryPoint(ReadFrame(decodingIndex));
        }

        internal IPictureDecoder CreateDecoder() => configuration.CreateDecoder();

        /// <summary>The data for the decoder</summary>
        internal byte[] Read(int decodingIndex)
        {
            return configuration.Convert(ReadFrame(decodingIndex), frames[decodingIndex].IsKeyFrame || decodingIndex == 0);
        }

        private byte[] ReadFrame(int decodingIndex)
        {
            lock (read)
            {
                try
                {
                    return read(decodingIndex);
                }
                catch (EndOfStreamException e)
                {
                    throw new InvalidDataException("The video is incomplete", e);
                }
            }
        }

        /// <summary>
        /// Decodes a frame with the reader that is closest to it. Fast if the last frames were read as well,
        /// even if several threads read different parts of the video.
        /// </summary>
        /// <param name="use">Receives the picture, which is only valid during the call</param>
        /// <returns>False if the frame is damaged and there is none after it</returns>
        public bool TryRead(int index, Action<DecodedPicture> use)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, FrameCount);

            var reader = TakeReader(index);
            var succeeded = false;
            try
            {
                var hasPicture = reader.TryRead(index, out var picture);
                if (hasPicture) use(picture);
                succeeded = true;
                return hasPicture;
            }
            finally
            {
                if (succeeded) ReturnReader(reader);
                else reader.Dispose();
            }
        }

        private VideoReader TakeReader(int index)
        {
            lock (idleReaders)
            {
                var reader = idleReaders.Where(x => x.CanContinue(index)).MaxBy(x => x.CurrentIndex);
                if (reader is null && idleReaders.Count >= MaximumIdleReaders) reader = idleReaders[0];
                if (reader is null) return new VideoReader(this);

                idleReaders.Remove(reader);
                return reader;
            }
        }

        private void ReturnReader(VideoReader reader)
        {
            lock (idleReaders)
            {
                idleReaders.Add(reader);
                if (idleReaders.Count <= MaximumIdleReaders) return;
                idleReaders[0].Dispose();
                idleReaders.RemoveAt(0);
            }
        }
    }
}
