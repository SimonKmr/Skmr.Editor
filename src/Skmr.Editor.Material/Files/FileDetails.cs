using SkiaSharp;
using Skmr.Editor.Engine.Bitstreams.AAC;
using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Containers;
using Skmr.Editor.Engine.Containers.Exif;
using Skmr.Editor.Engine.Containers.Mkv;
using Skmr.Editor.Engine.Containers.Mp4;
using Skmr.Editor.Engine.Containers.Wav;
using Skmr.Editor.Engine.Video;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Skmr.Editor.Material.Files
{
    public record DetailRow(string Name, string Value);

    public record DetailSection(string Title, IReadOnlyList<DetailRow> Rows);

    /// <summary>
    /// Reads what is known about a file. Values that it does not contain are left out, and the file is never changed.
    /// </summary>
    public static class FileDetails
    {
        private const double WordsPerSecond = 2.4;

        /// <summary>The rows of a section, without the ones that have no value</summary>
        private class Rows : List<DetailRow>
        {
            public void Add(string name, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value)) Add(new DetailRow(name, value));
            }
        }

        /// <summary>A track of any container</summary>
        private record MediaTrack(bool IsVideo, string Codec, byte[] Configuration, FrameSummary Frames)
        {
            /// <summary>The codec of "mp4a" and "mp4v"</summary>
            public int ObjectType { get; init; }
            public int Width { get; init; }
            public int Height { get; init; }
            public int Rotation { get; init; }
            public VideoColor Color { get; init; } = new();
            public string? DolbyVision { get; init; }
            public double SampleRate { get; init; }
            public int Channels { get; init; }
            public int BitsPerSample { get; init; }

            /// <summary>Of sound, more exact than its frames. Zero if it is not known</summary>
            public TimeSpan Duration { get; init; }
        }

        /// <summary>The frames themselves would need too much memory, uncompressed sound can have millions of them.</summary>
        private class FrameSummary
        {
            private TimeSpan first = TimeSpan.MaxValue, last = TimeSpan.MinValue;

            public int Count { get; private set; }
            public long Size { get; private set; }
            public TimeSpan Interval => Count < 2 ? TimeSpan.Zero : (last - first) / (Count - 1);
            public TimeSpan Duration => Count < 2 ? TimeSpan.Zero : last - first + Interval;

            public void Add(TimeSpan time, int size)
            {
                Count++;
                Size += size;
                if (time < first) first = time;
                if (time > last) last = time;
            }
        }

        /// <summary>Only reads the parts that are needed, but should not be used by the thread of the interface.</summary>
        public static IReadOnlyList<DetailSection> Read(string path, FileKind kind)
        {
            var result = new List<(string, Rows)> { ("File", ReadFile(path)) };
            try
            {
                switch (kind)
                {
                    case FileKind.Video: AddMedia(result, path); break;
                    case FileKind.Audio when IsWav(path): result.Add(("Sound", ReadWav(path))); break;
                    case FileKind.Audio: AddMedia(result, path); break;
                    case FileKind.Picture: AddPicture(result, path); break;
                    case FileKind.Script: result.Add(("Text", ReadText(File.ReadAllText(path)))); break;
                }
            }
            catch (Exception)
            {
                // The page of the file shows why it can not be read. What was found until then is still correct.
            }
            return CreateSections(result);
        }

        /// <summary>For the script of the project, which is not a file</summary>
        public static IReadOnlyList<DetailSection> ReadScript(string text) => CreateSections([("Text", ReadText(text))]);

        private static DetailSection[] CreateSections(IEnumerable<(string Title, Rows Rows)> sections)
            => sections.Where(x => x.Rows.Count > 0).Select(x => new DetailSection(x.Title, x.Rows)).ToArray();

        #region File

        private static Rows ReadFile(string path)
        {
            var file = new FileInfo(path);
            var rows = new Rows { { "Name", file.Name }, { "Folder", file.DirectoryName } };
            if (!file.Exists)
            {
                rows.Add("Size", "The file does not exist anymore");
                return rows;
            }
            rows.Add("Size", GetSize(file.Length));
            rows.Add("Format", GetFormat(file.Extension));
            rows.Add("Changed", GetDate(file.LastWriteTime));
            return rows;
        }

        public static string GetSize(string path)
        {
            var file = new FileInfo(path);
            return !file.Exists ? "The file does not exist anymore" : GetSize(file.Length);
        }

        public static string GetSize(long bytes) => bytes switch
        {
            0 => "Empty",
            < 1 << 20 => $"{Math.Max(1, bytes >> 10)} KB",
            < 1 << 30 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1 << 20):0.0} MB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1 << 30):0.00} GB"),
        };

        private static string GetFormat(string extension) => extension.ToLowerInvariant() switch
        {
            ".mp4" or ".m4v" or ".f4v" => "MP4",
            ".m4a" => "MP4 sound",
            ".mov" => "QuickTime",
            ".3gp" => "3GP",
            ".mkv" => "Matroska",
            ".webm" => "WebM",
            ".jpg" or ".jpeg" => "JPEG",
            ".webp" => "WebP",
            ".md" or ".markdown" => "Markdown",
            ".txt" => "Text",
            var x => x.TrimStart('.').ToUpperInvariant(),
        };

        private static string GetDate(DateTimeOffset date) => date.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

        #endregion

        #region Recording

        private static Rows CreateRecording(RecordingInfo info) => new()
        {
            { "Title", info.Title },
            { "Recorded", info.Date is { } date ? GetDate(date) : null },
            { "Device", info.Device },
            { "Software", info.Software },
            { "Location", info.Position is { } position ? GetPosition(position) : null },
        };

        private static string GetPosition(GeoPosition position) => string.Create(CultureInfo.InvariantCulture,
            $"{Math.Abs(position.Latitude):0.0000}° {(position.Latitude < 0 ? 'S' : 'N')}, {Math.Abs(position.Longitude):0.0000}° {(position.Longitude < 0 ? 'W' : 'E')}");

        #endregion

        #region Video and sound

        private static void AddMedia(List<(string, Rows)> result, string path)
        {
            var (recording, tracks) = IsMatroska(path) ? ReadMatroska(path) : ReadMp4(path);
            result.Add(("Recording", CreateRecording(recording)));

            var video = tracks.FirstOrDefault(x => x.IsVideo);
            if (video is not null) result.Add(("Video", CreateVideo(video, path)));
            var sounds = tracks.Where(x => !x.IsVideo).ToArray();
            for (int i = 0; i < sounds.Length; i++) result.Add((sounds.Length == 1 ? "Sound" : $"Sound {i + 1}", CreateSound(sounds[i], hasDuration: video is null)));
        }

        private static bool IsMatroska(string path)
        {
            using var stream = OpenFile(path);
            var start = new byte[4];
            stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            return start is [0x1A, 0x45, 0xDF, 0xA3];
        }

        private static FileStream OpenFile(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        private static (RecordingInfo, MediaTrack[]) ReadMp4(string path)
        {
            using var reader = new Mp4Reader(path);
            RecordingInfo recording;
            try
            {
                recording = reader.ReadRecording();
            }
            catch (Exception e) when (e is ArgumentException or InvalidDataException or IndexOutOfRangeException or FormatException or OverflowException)
            {
                recording = new();
            }
            return (recording, reader.Tracks.Where(x => x.IsVideo || x.IsAudio)
                .Select(x => new MediaTrack(x.IsVideo, x.SampleEntry, x.Configuration, Summarize(x.Frames))
                {
                    ObjectType = x.ObjectType,
                    BitsPerSample = x.BitsPerSample,
                    Duration = x.Duration,
                    Width = x.Width,
                    Height = x.Height,
                    Rotation = x.Rotation,
                    Color = x.Color,
                    DolbyVision = x.DolbyVision,
                    SampleRate = x.SamplingFrequency,
                    Channels = x.Channels,
                }).ToArray());
        }

        private static FrameSummary Summarize(IReadOnlyList<Mp4Frame> frames)
        {
            var result = new FrameSummary();
            foreach (var frame in frames) result.Add(frame.Timestamp, frame.Size);
            return result;
        }

        private static (RecordingInfo, MediaTrack[]) ReadMatroska(string path)
        {
            using var reader = new MkvReader(path);
            var frames = reader.Tracks.ToDictionary(x => x, _ => new FrameSummary());
            foreach (var frame in reader.Frames) frames[frame.Track].Add(frame.Timestamp, frame.Size);
            return (reader.Recording, reader.Tracks.Where(x => x.Type is MkvTrackType.Video or MkvTrackType.Audio)
                .Select(x => new MediaTrack(x.Type == MkvTrackType.Video, x.CodecId, x.CodecPrivate, frames[x])
                {
                    Width = x.Width,
                    Height = x.Height,
                    Color = x.Color,
                    SampleRate = x.SamplingFrequency,
                    Channels = x.Channels,
                }).ToArray());
        }

        private static Rows CreateVideo(MediaTrack track, string path)
        {
            var (duration, interval) = (track.Frames.Duration, track.Frames.Interval);
            var isTurned = track.Rotation % 180 != 0;
            var rows = new Rows
            {
                { "Codec", GetCodec(track) },
                { "Resolution", track.Width <= 0 ? null : $"{(isTurned ? track.Height : track.Width)} × {(isTurned ? track.Width : track.Height)}{(track.Rotation == 0 ? "" : $", turned {track.Rotation}°")}" },
            };
            if (interval > TimeSpan.Zero) rows.Add("Frame rate", string.Create(CultureInfo.InvariantCulture, $"{1 / interval.TotalSeconds:0.##} fps"));
            if (track.Frames.Count > 0) rows.Add("Duration", $"{GetTime(duration)}, {track.Frames.Count} frames");
            rows.Add("Bit rate", GetBitRate(track, duration));
            rows.Add("Color", GetColor(track, path));
            rows.Add("Dolby Vision", track.DolbyVision is null ? null : $"Profile {track.DolbyVision}");
            return rows;
        }

        private static Rows CreateSound(MediaTrack track, bool hasDuration)
        {
            var duration = track.Duration > TimeSpan.Zero ? track.Duration : track.Frames.Duration;
            var (sampleRate, channels) = (track.SampleRate, track.Channels);
            if (track.Codec is "mp4a" or "A_AAC" && track.Configuration.Length >= 2)
            {
                // Many programs always write two channels into the container
                var config = new AudioSpecificConfig(track.Configuration);
                (sampleRate, channels) = (config.OutputSampleRate, config.OutputChannels > 0 ? config.OutputChannels : channels);
            }
            return new Rows
            {
                { "Codec", GetCodec(track) },
                { "Format", GetSoundFormat(sampleRate, channels) },
                { "Duration", hasDuration && track.Frames.Count > 0 ? GetTime(duration) : null },
                { "Bit rate", GetBitRate(track, duration) },
            };
        }

        private static string? GetBitRate(MediaTrack track, TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero) return null;
            // The sizes of uncompressed sound in QuickTime files can be wrong
            var bits = track.Codec switch
            {
                "in24" => 24,
                "in32" or "fl32" => 32,
                "fl64" => 64,
                "sowt" or "twos" or "lpcm" => track.BitsPerSample,
                _ => 0,
            };
            var rate = bits > 0 ? track.SampleRate * track.Channels * bits : track.Frames.Size * 8 / duration.TotalSeconds;
            return rate >= 1e6 ? string.Create(CultureInfo.InvariantCulture, $"{rate / 1e6:0.0} Mbit/s") : $"{Math.Round(rate / 1e3)} kbit/s";
        }

        private static string GetCodec(MediaTrack track)
        {
            var data = track.Configuration;
            return track.Codec switch
            {
                // ISO/IEC 14496-1, table 5
                "mp4a" or "mp4v" when track.ObjectType is not (0 or 0x20 or 0x40) => track.ObjectType switch
                {
                    >= 0x60 and <= 0x65 => "MPEG-2",
                    0x66 or 0x67 or 0x68 => "AAC",
                    0x69 or 0x6B => "MP3",
                    0x6A => "MPEG-1",
                    0x6C => "JPEG",
                    0xA5 => "Dolby Digital",
                    0xDD => "Vorbis",
                    _ => track.Codec,
                },
                "avc1" or "avc3" or "V_MPEG4/ISO/AVC" => "H.264 (AVC)" + (data.Length < 2 ? "" : data[1] switch
                {
                    66 => ", Baseline",
                    77 => ", Main",
                    100 => ", High",
                    110 => ", High 10",
                    122 => ", High 4:2:2",
                    244 => ", High 4:4:4",
                    _ => "",
                }),
                "hvc1" or "hev1" or "V_MPEGH/ISO/HEVC" => "H.265 (HEVC)" + (data.Length < 2 ? "" : (data[1] & 0x1F) switch
                {
                    1 => ", Main",
                    2 => ", Main 10",
                    _ => "",
                }),
                "vp08" or "V_VP8" => "VP8",
                "vp09" or "V_VP9" => "VP9",
                "av01" or "V_AV1" => "AV1",
                "mp4v" or "V_MPEG4/ISO/ASP" => "MPEG-4",
                "apch" or "apcn" or "apcs" or "apco" or "ap4h" or "V_PRORES" => "ProRes",
                "mp4a" or "A_AAC" => "AAC",
                "A_OPUS" or "Opus" => "Opus",
                "A_VORBIS" => "Vorbis",
                "alac" or "A_ALAC" => "Apple Lossless",
                "jpeg" or "mjpa" or "V_MJPEG" => "Motion JPEG",
                "A_FLAC" or "fLaC" => "FLAC",
                "A_MPEG/L3" => "MP3",
                "ac-3" or "A_AC3" => "Dolby Digital",
                "ec-3" or "A_EAC3" => "Dolby Digital Plus",
                "lpcm" or "sowt" or "twos" or "in24" or "in32" or "fl32" or "fl64" or "A_PCM/FLOAT/IEEE" or "A_PCM/INT/LIT" or "A_PCM/INT/BIG" => "PCM",
                var x => x.Trim(),
            };
        }

        // The numbers are the ones of ITU-T H.273
        private static string GetColor(MediaTrack track, string path)
        {
            var transfer = track.Color.Transfer switch
            {
                16 => "HDR (PQ)",
                18 => "HDR (HLG)",
                VideoColor.Unknown => GetDecodedTransfer(path),
                _ => "SDR",
            };
            var matrix = track.Color.Matrix switch
            {
                1 => "BT.709",
                5 or 6 => "BT.601",
                9 or 10 => "BT.2020",
                _ => null,
            };
            // Of the configuration of H.265
            var bits = track.Codec is "hvc1" or "hev1" or "V_MPEGH/ISO/HEVC" && track.Configuration.Length > 17 ? $"{(track.Configuration[17] & 7) + 8} bit" : null;
            return string.Join(", ", new[] { transfer, matrix, bits }.Where(x => x is not null));
        }

        /// <summary>Not every container says it, but the pictures can contain it.</summary>
        private static string? GetDecodedTransfer(string path)
        {
            try
            {
                return VideoFile.Open(path).ColorFormat.Transfer switch
                {
                    ColorTransfer.Pq => "HDR (PQ)",
                    ColorTransfer.Hlg => "HDR (HLG)",
                    _ => "SDR",
                };
            }
            catch (Exception)
            {
                return null; // the codec is not supported
            }
        }

        private static string GetTime(TimeSpan duration)
        {
            var seconds = (int)Math.Round(duration.TotalSeconds);
            return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
        }

        private static string? GetSoundFormat(double sampleRate, int channels)
        {
            var rate = sampleRate <= 0 ? null : string.Create(CultureInfo.InvariantCulture, $"{sampleRate / 1000:0.###} kHz");
            var name = channels switch
            {
                <= 0 => null,
                1 => "mono",
                2 => "stereo",
                _ => $"{channels} channels",
            };
            return string.Join(", ", new[] { rate, name }.Where(x => x is not null));
        }

        private static bool IsWav(string path) => Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase);

        private static Rows ReadWav(string path)
        {
            using var reader = new WavReader(path);
            return new Rows
            {
                { "Codec", $"PCM, {reader.BitsPerSample} bit{(reader.SampleFormat == WavSampleFormat.Float ? " float" : "")}" },
                { "Format", GetSoundFormat(reader.SampleRate, reader.Channels) },
                { "Duration", GetTime(TimeSpan.FromSeconds(reader.Length / (double)reader.SampleRate)) },
                { "Bit rate", $"{Math.Round(reader.SampleRate * (double)reader.Channels * reader.BitsPerSample / 1000)} kbit/s" },
            };
        }

        #endregion

        #region Pictures and text

        private static void AddPicture(List<(string, Rows)> result, string path)
        {
            if (ExifReader.Read(path) is ExifInfo exif)
            {
                var rows = CreateRecording(exif.Recording);
                rows.Add("Lens", exif.Lens);
                rows.Add("Exposure", string.Join(", ", new[]
                {
                    exif.ExposureTime is double time ? GetExposure(time) : null,
                    exif.Aperture is double aperture ? string.Create(CultureInfo.InvariantCulture, $"f/{aperture:0.#}") : null,
                    exif.Iso is int iso ? $"ISO {iso}" : null,
                }.Where(x => x is not null)));
                if (exif.FocalLength is double length)
                {
                    rows.Add("Focal length", string.Create(CultureInfo.InvariantCulture, $"{length:0.#} mm") + (exif.EquivalentFocalLength is int equivalent ? $" (like {equivalent} mm)" : ""));
                }
                result.Add(("Recording", rows));
            }

            using var stream = OpenFile(path);
            using var codec = SKCodec.Create(stream);
            if (codec is null) return;
            var megapixels = codec.Info.Width * (double)codec.Info.Height / 1e6;
            result.Add(("Picture", new Rows
            {
                { "Resolution", $"{codec.Info.Width} × {codec.Info.Height}" },
                { "Megapixels", megapixels < 0.05 ? null : megapixels.ToString("0.0", CultureInfo.InvariantCulture) },
            }));
        }

        private static string GetExposure(double seconds)
            => seconds < 0.4 ? $"1/{Math.Round(1 / seconds)} s" : string.Create(CultureInfo.InvariantCulture, $"{seconds:0.#} s");

        private static Rows ReadText(string text)
        {
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            return new Rows
            {
                { "Words", $"{words}" },
                { "Spoken", words == 0 ? null : $"About {GetTime(TimeSpan.FromSeconds(Math.Max(1, words / WordsPerSecond)))}" },
            };
        }

        #endregion
    }
}
