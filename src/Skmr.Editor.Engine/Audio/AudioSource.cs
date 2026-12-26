using Skmr.Editor.Engine.Bitstreams.AAC;
using Skmr.Editor.Engine.Containers;
using Skmr.Editor.Engine.Containers.Mkv;
using Skmr.Editor.Engine.Containers.Mp4;
using Skmr.Editor.Engine.Containers.Wav;
using System.Text;

namespace Skmr.Editor.Engine.Audio
{
    /// <summary>An opened file with all of its sounds, which share the access to it.</summary>
    internal class AudioSource
    {
        private const string AacInMp4 = "mp4a";
        private const string AacInMatroska = "A_AAC";

        private static readonly FileCache<AudioSource> cache = new(path => new AudioSource(path));

        // Created when it is needed for the first time
        private readonly Func<AudioFile>[] create;
        private readonly AudioFile?[] files;

        public IReadOnlyList<AudioTrackInfo> Tracks { get; }

        /// <summary>Opens a file, or returns the one that is still in use.</summary>
        public static AudioSource Open(string path) => cache.Open(path);

        private AudioSource(string path)
        {
            var tracks = IsWav(path) ? OpenWav(path) : FileCache<AudioSource>.IsMatroska(path) ? OpenMatroska(path) : OpenMp4(path);
            Tracks = tracks.Select((x, i) => new AudioTrackInfo(i, x.Name)).ToArray();
            create = tracks.Select(x => x.Create).ToArray();
            files = new AudioFile?[create.Length];
        }

        /// <returns>Without any sound if there is no such track</returns>
        public AudioFile GetTrack(int index)
        {
            if (index < 0 || index >= create.Length) return new AudioFile();
            lock (files)
            {
                return files[index] ??= FileCache<AudioFile>.Read(create[index]);
            }
        }

        /// <exception cref="NotSupportedException">It is a known format that can not be read</exception>
        private static bool IsWav(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = new byte[4];
            stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            var format = Encoding.ASCII.GetString(start) switch
            {
                "RIFF" or "RF64" => "WAV",
                "OggS" => "Ogg",
                "fLaC" => "FLAC",
                var x when x.StartsWith("ID3") => "MP3",
                // Both begin their frames with the same bits, only MP3 has a layer
                _ when start[0] == 0xFF && (start[1] & 0xE0) == 0xE0 => (start[1] & 0x06) == 0 ? "AAC without a container" : "MP3",
                _ => "",
            };
            if (format is not ("" or "WAV")) throw new NotSupportedException($"{format} can not be read, only WAV and AAC in MP4, M4A or Matroska");
            return format == "WAV";
        }

        private (string Name, Func<AudioFile> Create)[] OpenWav(string path)
        {
            var wav = new WavReader(path);
            if (wav.Length > 0) return [("", () => new AudioFile(this, wav))];
            wav.Dispose();
            return [];
        }

        private (string Name, Func<AudioFile> Create)[] OpenMatroska(string path)
        {
            var reader = new MkvReader(path);
            var isUsed = false;
            try
            {
                var video = reader.Tracks.FirstOrDefault(x => x.Type == MkvTrackType.Video);
                var start = GetStart(reader.Frames.Where(x => x.Track == video).Select(x => x.Timestamp));
                var tracks = reader.Tracks.Where(x => x.Type == MkvTrackType.Audio).ToArray();
                isUsed = tracks.Any(x => x.CodecId == AacInMatroska);
                return Array.ConvertAll<MkvTrack, (string, Func<AudioFile>)>(tracks, track => (GetName(track.Name), () =>
                {
                    if (track.CodecId != AacInMatroska) throw UnsupportedCodec(track.CodecId);
                    var frames = reader.Frames.Where(x => x.Track == track).ToArray();
                    return new AudioFile(this, Array.ConvertAll(frames, x => x.Timestamp - track.CodecDelay - start), i => reader.ReadFrame(frames[i]), new AudioSpecificConfig(track.CodecPrivate));
                }));
            }
            finally
            {
                if (!isUsed) reader.Dispose();
            }
        }

        private (string Name, Func<AudioFile> Create)[] OpenMp4(string path)
        {
            var reader = new Mp4Reader(path);
            var isUsed = false;
            try
            {
                static bool IsAac(Mp4SourceTrack track) => track.SampleEntry == AacInMp4 && track.Configuration.Length > 0;

                var start = GetStart(reader.Tracks.FirstOrDefault(x => x.IsVideo)?.Frames.Select(x => x.Timestamp) ?? []);
                var tracks = reader.Tracks.Where(x => x.IsAudio).ToArray();
                isUsed = tracks.Any(IsAac);
                return Array.ConvertAll<Mp4SourceTrack, (string, Func<AudioFile>)>(tracks, track => (GetName(track.Name), () =>
                {
                    if (!IsAac(track)) throw UnsupportedCodec(track.SampleEntry == AacInMp4 ? "MP3" : track.SampleEntry);
                    return new AudioFile(this, track.Frames.Select(x => x.Timestamp - start).ToArray(), i => reader.ReadFrame(track.Frames[i]), new AudioSpecificConfig(track.Configuration));
                }));
            }
            finally
            {
                if (!isUsed) reader.Dispose();
            }
        }

        // The time of a video is counted from its first picture
        private static TimeSpan GetStart(IEnumerable<TimeSpan> videoTimes) => videoTimes.DefaultIfEmpty(TimeSpan.Zero).Min();

        // Many programs only write their own name or the one of a part of them
        private static string GetName(string name)
        {
            name = name.Trim();
            string[] meaningless = ["handle", "core media", "mainconcept", "audio media", "sound media", "simple_aac"];
            return meaningless.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase)) ? "" : name;
        }

        private static NotSupportedException UnsupportedCodec(string codec)
            => new($"The sound uses the codec {codec.Trim()}, only AAC is supported");
    }
}
