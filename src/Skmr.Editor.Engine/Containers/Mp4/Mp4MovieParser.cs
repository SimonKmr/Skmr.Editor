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
            foreach (var range in FindAll(movie, "trak")) tracks.Add(ReadTrack(movie.AsSpan(range)));

            if (tracks.All(x => x.Frames.Count == 0) && FindAll(movie, "mvex").Count > 0)
            {
                throw new NotSupportedException("Fragmented MP4 files are not supported");
            }
            return tracks.ToArray();
        }

        // Skips everything else, especially the media data
        private static byte[] ReadMovie(Stream stream)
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
            for (int position = 0; position + 8 <= parent.Length;)
            {
                long size = BinaryPrimitives.ReadUInt32BigEndian(parent[position..]);
                if (size == 0) size = parent.Length - position;
                if (size < 8 || size > parent.Length - position) break;

                var end = position + (int)size;
                if (Encoding.ASCII.GetString(parent.Slice(position + 4, 4)) == type) result.Add((position + 8)..end);
                position = end;
            }
            return result;
        }

        private static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> parent, params string[] path)
        {
            foreach (var type in path)
            {
                var ranges = FindAll(parent, type);
                if (ranges.Count == 0) return default;
                parent = parent[ranges[0]];
            }
            return parent;
        }

        private static Mp4SourceTrack ReadTrack(ReadOnlySpan<byte> track)
        {
            var media = Find(track, "mdia");
            var table = Find(media, "minf", "stbl");
            var header = Find(media, "mdhd");
            if (table.IsEmpty || header.IsEmpty) throw new InvalidDataException("An MP4 track is incomplete");

            var timeScale = BinaryPrimitives.ReadUInt32BigEndian(header[(header[0] == 1 ? 20 : 12)..]);
            if (timeScale == 0) throw new InvalidDataException("An MP4 track has no time scale");

            var result = new Mp4SourceTrack
            {
                Handler = Encoding.ASCII.GetString(Find(media, "hdlr").Slice(8, 4)),
                Frames = ReadFrames(table, timeScale),
            };
            ReadSampleEntry(Find(table, "stsd"), result);
            return result;
        }

        private static void ReadSampleEntry(ReadOnlySpan<byte> descriptions, Mp4SourceTrack track)
        {
            const int descriptionHeader = 8, atomHeader = 8, videoFields = 78;

            if (descriptions.Length < descriptionHeader + atomHeader) return;
            var entry = descriptions[descriptionHeader..];
            track.SampleEntry = Encoding.ASCII.GetString(entry.Slice(4, 4));

            if (!track.IsVideo || entry.Length < atomHeader + videoFields) return;
            track.Configuration = Find(entry[(atomHeader + videoFields)..], "avcC").ToArray();
        }

        private static Mp4Frame[] ReadFrames(ReadOnlySpan<byte> table, uint timeScale)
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
                var timestamp = TimeSpan.FromTicks((long)((Int128)times[i] * TimeSpan.TicksPerSecond / timeScale));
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
