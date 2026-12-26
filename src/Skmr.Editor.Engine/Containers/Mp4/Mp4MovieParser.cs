using System.Buffers.Binary;
using System.Text;

namespace Skmr.Editor.Engine.Containers.Mp4
{
    /// <summary>
    /// Builds a list of all frames from the sample tables of the moov atom.
    /// </summary>
    internal static class Mp4MovieParser
    {
        //ISO/IEC 14496-12
        private const int MaximumMovieSize = 1 << 30;

        public static Mp4SourceTrack[] ReadTracks(Stream stream)
        {
            var movie = ReadMovie(stream);
            var tracks = new List<Mp4SourceTrack>();
            var movieHeader = Find(movie, "mvhd");
            var movieTimeScale = movieHeader.IsEmpty ? 0 : ReadTimeScale(movieHeader);
            foreach (var range in FindAll(movie, "trak")) tracks.Add(ReadTrack(movie.AsSpan(range), movieTimeScale));

            if (tracks.All(x => x.Frames.Count == 0) && FindAll(movie, "mvex").Count > 0)
            {
                throw new NotSupportedException("Fragmented MP4 files are not supported");
            }
            return tracks.ToArray();
        }

        // Skips everything else, especially the media data
        public static byte[] ReadMovie(Stream stream)
        {
            var header = new byte[16];
            while (stream.Position + 8 <= stream.Length)
            {
                var start = stream.Position;
                stream.ReadExactly(header, 0, 8);
                long size = BinaryPrimitives.ReadUInt32BigEndian(header);
                var headerSize = 8;

                if (size == 1)
                {
                    stream.ReadExactly(header, 8, 8);
                    size = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8));
                    headerSize = 16;
                }
                if (size == 0) size = stream.Length - start; // until the end of the file
                if (size < headerSize || size > stream.Length - start) throw new InvalidDataException("The MP4 file is damaged or incomplete");

                if (Encoding.ASCII.GetString(header, 4, 4) == "moov")
                {
                    if (size > MaximumMovieSize) throw new InvalidDataException("The index of the MP4 file is too large");
                    var movie = new byte[size - headerSize];
                    stream.ReadExactly(movie);
                    return movie;
                }
                stream.Position = start + size;
            }
            throw new InvalidDataException("The MP4 file has no index (moov), probably the recording was not completed");
        }

        /// <returns>The content of all atoms of this type, without their headers</returns>
        private static List<Range> FindAll(ReadOnlySpan<byte> parent, string type)
        {
            var result = new List<Range>();
            foreach (var atom in GetAtoms(parent))
            {
                if (atom.Type == type) result.Add(atom.Content);
            }
            return result;
        }

        /// <returns>All atoms in this one, the content is without their headers</returns>
        public static List<(string Type, Range Content)> GetAtoms(ReadOnlySpan<byte> parent)
        {
            var result = new List<(string, Range)>();
            for (int position = 0; position + 8 <= parent.Length;)
            {
                long size = BinaryPrimitives.ReadUInt32BigEndian(parent[position..]);
                if (size == 0) size = parent.Length - position;
                if (size < 8 || size > parent.Length - position) break;

                var end = position + (int)size;
                result.Add((Encoding.Latin1.GetString(parent.Slice(position + 4, 4)), (position + 8)..end));
                position = end;
            }
            return result;
        }

        public static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> parent, params string[] path)
        {
            foreach (var type in path)
            {
                var ranges = FindAll(parent, type);
                if (ranges.Count == 0) return default;
                parent = parent[ranges[0]];
            }
            return parent;
        }

        private static Mp4SourceTrack ReadTrack(ReadOnlySpan<byte> track, uint movieTimeScale)
        {
            var media = Find(track, "mdia");
            var table = Find(media, "minf", "stbl");
            var header = Find(media, "mdhd");
            if (table.IsEmpty || header.IsEmpty) throw new InvalidDataException("An MP4 track is incomplete");

            var timeScale = ReadTimeScale(header);
            if (timeScale == 0) throw new InvalidDataException("An MP4 track has no time scale");

            var result = new Mp4SourceTrack
            {
                Rotation = ReadRotation(Find(track, "tkhd")),
                Duration = ReadDuration(header, timeScale),
                Handler = Encoding.ASCII.GetString(Find(media, "hdlr").Slice(8, 4)),
                Name = ReadName(track, Find(media, "hdlr")),
            };
            ReadSampleEntry(Find(table, "stsd"), result);
            var offset = ReadOffset(Find(track, "edts", "elst"), timeScale, movieTimeScale);
            result.Frames = (result.IsAudio ? ReadUncompressedFrames(result.SampleEntry, table, timeScale, offset) : null) ?? ReadFrames(table, timeScale, offset);
            // Rates above 65535 Hz do not fit into the entry
            if (result.IsAudio && result.SamplingFrequency == 0) result.SamplingFrequency = timeScale;
            return result;
        }

        private static string ReadName(ReadOnlySpan<byte> track, ReadOnlySpan<byte> handler)
        {
            const int handlerFields = 24;

            var name = GetText(Find(track, "udta", "name"));
            if (name.Length > 0 || handler.Length <= handlerFields) return name;
            var text = handler[handlerFields..];
            // QuickTime begins it with its length
            return GetText(text[0] == text.Length - 1 ? text[1..] : text);

            static string GetText(ReadOnlySpan<byte> data)
            {
                var end = data.IndexOf((byte)0);
                return Encoding.UTF8.GetString(end < 0 ? data : data[..end]).Trim();
            }
        }

        /// <summary>Phones store the pictures as the sensor delivers them, and how the phone was held in a matrix.</summary>
        private static int ReadRotation(ReadOnlySpan<byte> header)
        {
            if (header.IsEmpty) return 0;
            var matrix = header[0] == 1 ? 52 : 40;
            if (header.Length < matrix + 20) return 0;

            // Where the right side of the picture points to
            var x = BinaryPrimitives.ReadInt32BigEndian(header[matrix..]);
            var y = BinaryPrimitives.ReadInt32BigEndian(header[(matrix + 4)..]);
            var isMirrored = x < 0 && BinaryPrimitives.ReadInt32BigEndian(header[(matrix + 16)..]) > 0;
            return (x, y) switch
            {
                (0, > 0) => 90,
                ( < 0, 0) when !isMirrored => 180,
                (0, < 0) => 270,
                _ => 0,
            };
        }

        // mvhd and mdhd have the same structure
        private static uint ReadTimeScale(ReadOnlySpan<byte> header)
        {
            return BinaryPrimitives.ReadUInt32BigEndian(header[(header[0] == 1 ? 20 : 12)..]);
        }

        private static TimeSpan ReadDuration(ReadOnlySpan<byte> header, uint timeScale)
        {
            var isLarge = header[0] == 1;
            if (header.Length < (isLarge ? 32 : 20)) return TimeSpan.Zero;
            var duration = isLarge ? BinaryPrimitives.ReadUInt64BigEndian(header[24..]) : BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
            // All bits are set if it is not known
            return duration == (isLarge ? ulong.MaxValue : uint.MaxValue) || duration / timeScale > (ulong)TimeSpan.MaxValue.TotalSeconds - 1
                ? TimeSpan.Zero : TimeSpan.FromSeconds(duration / (double)timeScale);
        }

        /// <summary>Reads how much later the track starts, usually negative to skip the beginning.</summary>
        private static TimeSpan ReadOffset(ReadOnlySpan<byte> editList, uint timeScale, uint movieTimeScale)
        {
            if (editList.Length < 8) return TimeSpan.Zero;

            var isLarge = editList[0] == 1;
            var entrySize = isLarge ? 20 : 12;
            var count = BinaryPrimitives.ReadUInt32BigEndian(editList[4..]);
            var emptyDuration = TimeSpan.Zero;

            for (int i = 0; i < count && 8 + (i + 1) * entrySize <= editList.Length; i++)
            {
                var entry = editList[(8 + i * entrySize)..];
                var duration = isLarge ? BinaryPrimitives.ReadInt64BigEndian(entry) : BinaryPrimitives.ReadUInt32BigEndian(entry);
                var mediaTime = isLarge ? BinaryPrimitives.ReadInt64BigEndian(entry[8..]) : BinaryPrimitives.ReadInt32BigEndian(entry[4..]);

                // Further entries would cut the track, which only editing software does
                if (mediaTime >= 0) return emptyDuration - TimeSpan.FromSeconds(mediaTime / (double)timeScale);
                if (movieTimeScale > 0) emptyDuration += TimeSpan.FromSeconds(duration / (double)movieTimeScale);
            }
            return emptyDuration;
        }

        private static void ReadSampleEntry(ReadOnlySpan<byte> descriptions, Mp4SourceTrack track)
        {
            const int descriptionHeader = 8, atomHeader = 8, videoFields = 78;

            if (descriptions.Length < descriptionHeader + atomHeader) return;
            var entry = descriptions[descriptionHeader..];
            track.SampleEntry = Encoding.ASCII.GetString(entry.Slice(4, 4));

            if (track.IsAudio)
            {
                (track.ObjectType, track.Configuration) = ReadAudioConfiguration(entry);
                ReadSoundFormat(entry, track);
            }
            if (!track.IsVideo || entry.Length < atomHeader + videoFields) return;
            track.Width = BinaryPrimitives.ReadUInt16BigEndian(entry[32..]);
            track.Height = BinaryPrimitives.ReadUInt16BigEndian(entry[34..]);
            var children = entry[(atomHeader + videoFields)..];
            var configuration = Find(children, "avcC");
            track.Configuration = (configuration.IsEmpty ? Find(children, "hvcC") : configuration).ToArray();
            track.Color = ReadColor(children);
            track.DolbyVision = ReadDolbyVision(children);
            var descriptors = Find(children, "esds");
            if (descriptors.Length >= 4) track.ObjectType = ReadDecoderConfiguration(descriptors[4..]).ObjectType;
        }

        private static void ReadSoundFormat(ReadOnlySpan<byte> entry, Mp4SourceTrack track)
        {
            if (entry.Length < 36) return;
            var version = BinaryPrimitives.ReadUInt16BigEndian(entry[16..]);
            if (version == 2)
            {
                if (entry.Length < 52) return;
                track.SamplingFrequency = BinaryPrimitives.ReadDoubleBigEndian(entry[40..]);
                track.Channels = BinaryPrimitives.ReadInt32BigEndian(entry[48..]);
                if (entry.Length >= 60) track.BitsPerSample = BinaryPrimitives.ReadInt32BigEndian(entry[56..]);
                return;
            }
            track.SamplingFrequency = BinaryPrimitives.ReadUInt32BigEndian(entry[32..]) / 65536.0;
            track.Channels = BinaryPrimitives.ReadUInt16BigEndian(entry[24..]);
            track.BitsPerSample = BinaryPrimitives.ReadUInt16BigEndian(entry[26..]);
        }

        // Version, profile with 7 bits, level and flags, and to which other format the video is compatible
        private static string? ReadDolbyVision(ReadOnlySpan<byte> children)
        {
            var configuration = Find(children, "dvcC");
            if (configuration.IsEmpty) configuration = Find(children, "dvvC");
            if (configuration.Length < 5) return null;
            var (profile, compatibility) = (configuration[2] >> 1, configuration[4] >> 4);
            return compatibility == 0 ? $"{profile}" : $"{profile}.{compatibility}";
        }

        private static VideoColor ReadColor(ReadOnlySpan<byte> children)
        {
            // Type, primaries, transfer and matrix. Other types contain a profile.
            var color = Find(children, "colr");
            if (color.Length >= 10 && Encoding.ASCII.GetString(color[..4]) is "nclx" or "nclc")
            {
                return new VideoColor(BinaryPrimitives.ReadUInt16BigEndian(color[6..]), BinaryPrimitives.ReadUInt16BigEndian(color[8..]));
            }

            // Version, profile, level, bits, primaries, transfer and matrix
            var vp9 = Find(children, "vpcC");
            return vp9.Length >= 10 ? new VideoColor(vp9[8], vp9[9]) : new VideoColor();
        }

        private static (int ObjectType, byte[] Configuration) ReadAudioConfiguration(ReadOnlySpan<byte> entry)
        {
            const int atomHeader = 8, versionOffset = 16, audioFields = 28;
            if (entry.Length < atomHeader + audioFields) return (0, []);

            // QuickTime adds fields and can store the configuration one level deeper
            var version = BinaryPrimitives.ReadUInt16BigEndian(entry[versionOffset..]);
            var fields = audioFields + (version == 1 ? 16 : version == 2 ? 36 : 0);
            if (entry.Length < atomHeader + fields) return (0, []);

            var children = entry[(atomHeader + fields)..];
            var descriptors = Find(children, "esds");
            if (descriptors.IsEmpty) descriptors = Find(children, "wave", "esds");
            return descriptors.Length < 4 ? (0, []) : ReadDecoderConfiguration(descriptors[4..]);
        }

        // ISO/IEC 14496-1, each descriptor consists of a tag, its size and the content
        private static (int ObjectType, byte[] Configuration) ReadDecoderConfiguration(ReadOnlySpan<byte> data)
        {
            const int elementaryStream = 3, decoderConfig = 4, decoderSpecificInfo = 5;
            const byte mpeg4Audio = 0x40, mpeg2LowComplexity = 0x67;

            var objectType = 0;
            while (data.Length >= 2)
            {
                var tag = data[0];
                int size = 0, position = 1;
                byte value;
                do
                {
                    value = data[position++];
                    size = size << 7 | value & 0x7F;
                } while ((value & 0x80) != 0 && position < data.Length && position < 5);

                data = data[position..];
                if (size > data.Length) return (objectType, []);

                switch (tag)
                {
                    case elementaryStream:
                        var flags = data[2];
                        var skip = 3;
                        if ((flags & 0x80) != 0) skip += 2; // depends on another stream
                        if ((flags & 0x40) != 0) skip += 1 + data[skip]; // address
                        if ((flags & 0x20) != 0) skip += 2; // clock reference
                        data = data[skip..];
                        break;
                    case decoderConfig:
                        if (data.Length < 13) return (objectType, []);
                        objectType = data[0];
                        if (objectType is not (mpeg4Audio or mpeg2LowComplexity)) return (objectType, []); // for example MP3
                        data = data[13..];
                        break;
                    case decoderSpecificInfo:
                        return (objectType, data[..size].ToArray());
                    default:
                        data = data[size..];
                        break;
                }
            }
            return (objectType, []);
        }

        /// <summary>
        /// Every sample of uncompressed sound is a frame of its own, which would be hundreds of millions in long recordings.
        /// The ones that are stored together become a single frame.
        /// </summary>
        /// <returns>null for all other codecs, and if the frames are not equal</returns>
        private static Mp4Frame[]? ReadUncompressedFrames(string codec, ReadOnlySpan<byte> table, uint timeScale, TimeSpan offset)
        {
            if (codec is not ("sowt" or "twos" or "lpcm" or "ipcm" or "fpcm" or "in24" or "in32" or "fl32" or "fl64" or "raw " or "ulaw" or "alaw")) return null;

            var sizes = Find(table, "stsz");
            var durations = ReadTable(Find(table, "stts"), 2);
            if (sizes.Length < 12 || durations.Length != 2 || !Find(table, "ctts").IsEmpty) return null;
            var (size, count) = (BinaryPrimitives.ReadInt32BigEndian(sizes[4..]), (long)BinaryPrimitives.ReadUInt32BigEndian(sizes[8..]));
            if (size <= 0) return null;

            var chunks = ReadChunks(table);
            var groups = ReadTable(Find(table, "stsc"), 3); // first chunk, frames per chunk, description
            var result = new List<Mp4Frame>(chunks.Length);
            long sample = 0;
            for (int i = 0; i < groups.Length; i += 3)
            {
                var end = i + 3 < groups.Length ? groups[i + 3] - 1L : chunks.Length;
                for (long chunk = groups[i] - 1L; chunk >= 0 && chunk < Math.Min(end, chunks.Length) && sample < count; chunk++)
                {
                    var length = Math.Min(groups[i + 1], count - sample);
                    if (length == 0 || length * size > int.MaxValue) return null;
                    var time = TimeSpan.FromTicks((long)((Int128)sample * durations[1] * TimeSpan.TicksPerSecond / timeScale));
                    result.Add(new Mp4Frame(offset + time, true, chunks[chunk], (int)(length * size)));
                    sample += length;
                }
            }
            return sample < count ? throw new InvalidDataException("The index of the MP4 file is incomplete") : result.ToArray();
        }

        private static Mp4Frame[] ReadFrames(ReadOnlySpan<byte> table, uint timeScale, TimeSpan offset)
        {
            var sizes = ReadSizes(Find(table, "stsz"));
            var positions = ReadPositions(table, sizes);
            var times = ReadTimes(table, sizes.Length);

            // Without this table every frame is a key frame
            var syncTable = Find(table, "stss");
            var isKeyFrame = new bool[sizes.Length];
            Array.Fill(isKeyFrame, syncTable.IsEmpty);
            foreach (var number in ReadTable(syncTable, 1))
            {
                if (number >= 1 && number <= sizes.Length) isKeyFrame[number - 1] = true;
            }

            var result = new Mp4Frame[sizes.Length];
            for (int i = 0; i < result.Length; i++)
            {
                var timestamp = offset + TimeSpan.FromTicks((long)((Int128)times[i] * TimeSpan.TicksPerSecond / timeScale));
                result[i] = new Mp4Frame(timestamp, isKeyFrame[i], positions[i], sizes[i]);
            }
            return result;
        }

        private static int[] ReadSizes(ReadOnlySpan<byte> content)
        {
            if (content.Length < 12) return [];

            var fixedSize = BinaryPrimitives.ReadInt32BigEndian(content[4..]);
            var result = new int[BinaryPrimitives.ReadInt32BigEndian(content[8..])];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = fixedSize != 0 ? fixedSize : BinaryPrimitives.ReadInt32BigEndian(content[(12 + i * 4)..]);
                if (result[i] < 0) throw new InvalidDataException("Invalid frame size in the MP4 file");
            }
            return result;
        }

        private static long[] ReadPositions(ReadOnlySpan<byte> table, int[] sizes)
        {
            var chunks = ReadChunks(table);
            var groups = ReadTable(Find(table, "stsc"), 3); // first chunk, frames per chunk, description
            var result = new long[sizes.Length];
            var sample = 0;

            for (int i = 0; i < groups.Length; i += 3)
            {
                var end = i + 3 < groups.Length ? groups[i + 3] - 1 : (uint)chunks.Length;
                for (long chunk = groups[i] - 1L; chunk >= 0 && chunk < Math.Min(end, chunks.Length); chunk++)
                {
                    var position = chunks[chunk];
                    for (uint j = 0; j < groups[i + 1] && sample < sizes.Length; j++)
                    {
                        result[sample] = position;
                        position += sizes[sample++];
                    }
                }
            }

            if (sample < sizes.Length) throw new InvalidDataException("The index of the MP4 file is incomplete");
            return result;
        }

        private static long[] ReadChunks(ReadOnlySpan<byte> table)
        {
            var small = ReadTable(Find(table, "stco"), 1);
            if (small.Length > 0) return Array.ConvertAll(small, x => (long)x);

            var large = ReadTable(Find(table, "co64"), 2);
            var result = new long[large.Length / 2];
            for (int i = 0; i < result.Length; i++) result[i] = (long)large[i * 2] << 32 | large[i * 2 + 1];
            return result;
        }

        // The time of decoding plus the offset until the frame is displayed
        private static long[] ReadTimes(ReadOnlySpan<byte> table, int count)
        {
            var result = new long[count];
            var durations = ReadTable(Find(table, "stts"), 2);
            var sample = 0;
            long time = 0;
            for (int i = 0; i < durations.Length; i += 2)
            {
                for (uint j = 0; j < durations[i] && sample < count; j++)
                {
                    result[sample++] = time;
                    time += durations[i + 1];
                }
            }

            var offsets = ReadTable(Find(table, "ctts"), 2);
            sample = 0;
            for (int i = 0; i < offsets.Length; i += 2)
            {
                // Signed in version 1, and in version 0 no useful value is that large
                for (uint j = 0; j < offsets[i] && sample < count; j++) result[sample++] += (int)offsets[i + 1];
            }
            return result;
        }

        /// <summary>Reads a table that starts with version, flags and the number of entries.</summary>
        private static uint[] ReadTable(ReadOnlySpan<byte> content, int valuesPerEntry)
        {
            if (content.Length < 8) return [];

            var count = (long)BinaryPrimitives.ReadUInt32BigEndian(content[4..]) * valuesPerEntry;
            content = content[8..];
            if (count * 4 > content.Length) throw new InvalidDataException("The index of the MP4 file is damaged");

            var result = new uint[count];
            for (int i = 0; i < result.Length; i++) result[i] = BinaryPrimitives.ReadUInt32BigEndian(content[(i * 4)..]);
            return result;
        }
    }
}
