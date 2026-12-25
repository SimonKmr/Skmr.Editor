using System.Buffers.Binary;
using System.IO.Compression;

namespace Skmr.Editor.Engine.Containers.Mkv
{
    /// <summary>
    /// Reads tracks and frames of Matroska and WebM files, independent of the codec.
    /// Only the positions of the frames are kept in memory.
    /// </summary>
    public class MkvReader : IVideoContainer, IDisposable
    {
        //https://www.matroska.org/technical/elements.html
        private const int NanosecondsPerTimeSpanTick = 100;

        private readonly record struct Block(
            ulong TrackNumber, long Timestamp, int LaceIndex, bool IsKeyFrame, long Position, int Size);

        private readonly Stream stream;
        private readonly EbmlReader reader;
        private readonly List<MkvTrack> tracks = new();
        private readonly List<Block> blocks = new();
        private ulong timestampScale = 1_000_000;
        private double duration;
        private readonly Dictionary<string, string> tags = new(StringComparer.OrdinalIgnoreCase);
        private DateTimeOffset? date;
        private string? title, writingApp;

        public IReadOnlyList<MkvTrack> Tracks => tracks;

        /// <summary>All frames of all tracks in the order in which they are stored</summary>
        public IReadOnlyList<MkvFrame> Frames { get; }

        /// <summary>Zero if the file does not contain it</summary>
        public TimeSpan Duration { get; }

        /// <summary>Date, device and position of the recording</summary>
        public RecordingInfo Recording { get; }

        public MkvReader(string path) : this(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
        }

        /// <param name="stream">Has to be seekable and is closed by Dispose</param>
        public MkvReader(Stream stream)
        {
            this.stream = stream;
            reader = new EbmlReader(stream);

            try
            {
                ReadFile();
                Frames = CreateFrames();
                Duration = ToTimeSpan(duration);
                try
                {
                    Recording = CreateRecording();
                }
                catch (Exception e) when (e is FormatException or ArgumentException or OverflowException)
                {
                    // The video can be used without it
                    Recording = new RecordingInfo();
                }
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        public byte[] ReadFrame(MkvFrame frame)
        {
            reader.Position = frame.Position;
            var data = reader.ReadBytes(frame.Size);

            // The encoding that was applied last is stored last
            foreach (var encoding in Enumerable.Reverse(frame.Track.Encodings))
            {
                data = Decode(data, encoding);
            }
            return data;
        }

        /// <summary>
        /// The frames of each video track one after another, as they are stored in the file.
        /// </summary>
        public Stream[] GetVideoStreams()
        {
            return tracks.Where(x => x.Type == MkvTrackType.Video).Select(track =>
            {
                var result = new MemoryStream();
                foreach (var frame in Frames.Where(x => x.Track == track))
                {
                    result.Write(ReadFrame(frame));
                }
                result.Position = 0;
                return (Stream)result;
            }).ToArray();
        }

        public void Dispose()
        {
            stream.Dispose();
            GC.SuppressFinalize(this);
        }

        private void ReadFile()
        {
            var header = reader.ReadElement(reader.Length);
            if (header.Id != ElementId.Ebml) throw new InvalidDataException("Not a Matroska file");

            var docType = "";
            foreach (var element in reader.ReadChildren(header))
            {
                if (element.Id == ElementId.DocType) docType = reader.ReadText(element);
            }

            if (docType is not ("matroska" or "webm"))
            {
                throw new InvalidDataException($"Unsupported EBML document type '{docType}'");
            }

            while (reader.Position < reader.Length)
            {
                var element = reader.ReadElement(reader.Length);
                if (element.Id == ElementId.Segment)
                {
                    ReadSegment(element);
                    return;
                }
                reader.Position = element.End;
            }

            throw new InvalidDataException("The file does not contain a segment");
        }

        private void ReadSegment(EbmlElement segment)
        {
            while (reader.Position < segment.End)
            {
                var element = reader.ReadElement(segment.End);
                switch (element.Id)
                {
                    case ElementId.Info: ReadInfo(element); break;
                    case ElementId.Tracks: ReadTracks(element); break;
                    case ElementId.Tags: ReadTags(element); break;
                    case ElementId.Cluster:
                        ReadCluster(element);
                        continue; // sets the position itself, because the size can be unknown
                }
                reader.Position = element.End;
            }
        }

        private void ReadInfo(EbmlElement info)
        {
            foreach (var element in reader.ReadChildren(info))
            {
                switch (element.Id)
                {
                    case ElementId.TimestampScale: timestampScale = reader.ReadUInt(element); break;
                    case ElementId.Duration: duration = reader.ReadFloat(element); break;
                    case ElementId.DateUtc: date = ReadDate(element); break;
                    case ElementId.Title: title = reader.ReadText(element); break;
                    case ElementId.WritingApp: writingApp = reader.ReadText(element); break;
                }
            }
        }

        // Nanoseconds since 2001
        private DateTimeOffset? ReadDate(EbmlElement element)
        {
            if (element.Size != 8) return null;
            var start = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
            return start.AddTicks((long)reader.ReadUInt(element) / NanosecondsPerTimeSpanTick).ToLocalTime();
        }

        // Only of the complete file, for example the encoder of every track has the same name as the program
        private void ReadTags(EbmlElement parent)
        {
            try
            {
                ReadTagElements(parent);
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            {
                // The video can be used without them
            }
        }

        private void ReadTagElements(EbmlElement parent)
        {
            foreach (var tag in reader.ReadChildren(parent))
            {
                if (tag.Id != ElementId.Tag) continue;
                var values = new List<(string, string)>();
                var isPart = false;
                foreach (var element in reader.ReadChildren(tag))
                {
                    if (element.Id == ElementId.Targets)
                    {
                        foreach (var x in reader.ReadChildren(element))
                        {
                            var isUid = x.Id is ElementId.TagTrackUid or ElementId.TagEditionUid or ElementId.TagChapterUid or ElementId.TagAttachmentUid;
                            isPart |= isUid && reader.ReadUInt(x) != 0;
                        }
                    }
                    if (element.Id != ElementId.SimpleTag) continue;

                    string name = "", value = "";
                    foreach (var x in reader.ReadChildren(element))
                    {
                        if (x.Id == ElementId.TagName) name = reader.ReadText(x);
                        if (x.Id == ElementId.TagString) value = reader.ReadText(x);
                    }
                    values.Add((name, value));
                }
                if (isPart) continue;
                foreach (var (name, value) in values) tags.TryAdd(name, value);
            }
        }

        private RecordingInfo CreateRecording()
        {
            // Converted files keep the names of the original
            string? Get(params string[] names) => names.Select(x => RecordingInfo.Clean(tags.GetValueOrDefault(x))).FirstOrDefault(x => x is not null);
            return new RecordingInfo
            {
                Date = RecordingInfo.ParseDate(Get("COM.APPLE.QUICKTIME.CREATIONDATE", "DATE_RECORDED", "CREATION_TIME")) ?? date,
                Title = RecordingInfo.Clean(title) ?? Get("TITLE"),
                Device = RecordingInfo.GetDevice(Get("COM.APPLE.QUICKTIME.MAKE", "MAKE"), Get("COM.APPLE.QUICKTIME.MODEL", "MODEL")),
                Software = RecordingInfo.Clean(writingApp),
                Position = Get("COM.APPLE.QUICKTIME.LOCATION.ISO6709", "LOCATION") is string position ? GeoPosition.Parse(position) : null,
            };
        }

        private void ReadTracks(EbmlElement parent)
        {
            foreach (var element in reader.ReadChildren(parent))
            {
                if (element.Id == ElementId.TrackEntry) tracks.Add(ReadTrack(element));
            }
        }

        private MkvTrack ReadTrack(EbmlElement entry)
        {
            var track = new MkvTrack();
            foreach (var element in reader.ReadChildren(entry))
            {
                switch (element.Id)
                {
                    case ElementId.TrackNumber: track.Number = reader.ReadUInt(element); break;
                    case ElementId.TrackType: track.Type = (MkvTrackType)reader.ReadUInt(element); break;
                    case ElementId.CodecId: track.CodecId = reader.ReadText(element); break;
                    case ElementId.CodecPrivate: track.CodecPrivate = reader.ReadBinary(element); break;
                    case ElementId.Name: track.Name = reader.ReadText(element); break;
                    case ElementId.Language: track.Language = reader.ReadText(element); break;
                    case ElementId.DefaultDuration:
                        track.DefaultDuration = FromNanoseconds(reader.ReadUInt(element));
                        break;
                    case ElementId.CodecDelay:
                        track.CodecDelay = FromNanoseconds(reader.ReadUInt(element));
                        break;
                    case ElementId.Video:
                        foreach (var x in reader.ReadChildren(element))
                        {
                            if (x.Id == ElementId.PixelWidth) track.Width = (int)reader.ReadUInt(x);
                            if (x.Id == ElementId.PixelHeight) track.Height = (int)reader.ReadUInt(x);
                            if (x.Id == ElementId.Colour) track.Color = ReadColor(x);
                        }
                        break;
                    case ElementId.Audio:
                        track.SamplingFrequency = 8000; // default values of the specification
                        track.Channels = 1;
                        foreach (var x in reader.ReadChildren(element))
                        {
                            if (x.Id == ElementId.SamplingFrequency) track.SamplingFrequency = reader.ReadFloat(x);
                            if (x.Id == ElementId.Channels) track.Channels = (int)reader.ReadUInt(x);
                        }
                        break;
                    case ElementId.ContentEncodings:
                        foreach (var x in reader.ReadChildren(element))
                        {
                            if (x.Id == ElementId.ContentEncoding) track.Encodings.Add(ReadContentEncoding(x));
                        }
                        break;
                }
            }
            return track;
        }

        private VideoColor ReadColor(EbmlElement parent)
        {
            var color = new VideoColor();
            foreach (var x in reader.ReadChildren(parent))
            {
                if (x.Id == ElementId.TransferCharacteristics) color = color with { Transfer = (int)reader.ReadUInt(x) };
                if (x.Id == ElementId.MatrixCoefficients) color = color with { Matrix = (int)reader.ReadUInt(x) };
            }
            return color;
        }

        private MkvTrack.ContentEncoding ReadContentEncoding(EbmlElement parent)
        {
            var result = new MkvTrack.ContentEncoding();
            foreach (var element in reader.ReadChildren(parent))
            {
                switch (element.Id)
                {
                    case ElementId.ContentEncodingScope: result.Scope = reader.ReadUInt(element); break;
                    case ElementId.ContentEncodingType: result.Type = reader.ReadUInt(element); break;
                    case ElementId.ContentCompression:
                        foreach (var x in reader.ReadChildren(element))
                        {
                            if (x.Id == ElementId.ContentCompAlgo) result.Algorithm = reader.ReadUInt(x);
                            if (x.Id == ElementId.ContentCompSettings) result.Settings = reader.ReadBinary(x);
                        }
                        break;
                }
            }
            return result;
        }

        private static byte[] Decode(byte[] data, MkvTrack.ContentEncoding encoding)
        {
            const ulong frameScope = 1, compression = 0, zlib = 0, headerStripping = 3;

            if ((encoding.Scope & frameScope) == 0) return data;

            if (encoding.Type == compression && encoding.Algorithm == headerStripping)
            {
                return [.. encoding.Settings, .. data];
            }

            if (encoding.Type == compression && encoding.Algorithm == zlib)
            {
                using var input = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
                using var output = new MemoryStream();
                input.CopyTo(output);
                return output.ToArray();
            }

            throw new NotSupportedException("The track is encrypted or uses an unsupported compression");
        }

        private void ReadCluster(EbmlElement cluster)
        {
            long clusterTimestamp = 0;

            while (reader.Position < cluster.End)
            {
                var start = reader.Position;
                var element = reader.ReadElement(cluster.End);

                // Live recordings do not know the cluster size, it ends at the next top level element
                if (cluster.HasUnknownSize && IsTopLevel(element.Id))
                {
                    reader.Position = start;
                    return;
                }

                switch (element.Id)
                {
                    case ElementId.Timestamp: clusterTimestamp = (long)reader.ReadUInt(element); break;
                    case ElementId.SimpleBlock: ReadBlock(element, clusterTimestamp, isKeyFrame: null); break;
                    case ElementId.BlockGroup: ReadBlockGroup(element, clusterTimestamp); break;
                }
                reader.Position = element.End;
            }
        }

        private static bool IsTopLevel(ElementId id) => id
            is ElementId.Cluster
            or ElementId.Cues
            or ElementId.Info
            or ElementId.Tracks
            or ElementId.SeekHead
            or ElementId.Tags
            or ElementId.Chapters
            or ElementId.Attachments;

        private void ReadBlockGroup(EbmlElement group, long clusterTimestamp)
        {
            EbmlElement? block = null;
            var hasReference = false;

            foreach (var element in reader.ReadChildren(group))
            {
                if (element.Id == ElementId.Block) block = element;
                if (element.Id == ElementId.ReferenceBlock) hasReference = true;
            }

            if (block is null) return;

            reader.Position = block.Value.DataStart;
            ReadBlock(block.Value, clusterTimestamp, isKeyFrame: !hasReference);
        }

        /// <param name="isKeyFrame">Null for simple blocks, they contain the information themselves</param>
        private void ReadBlock(EbmlElement element, long clusterTimestamp, bool? isKeyFrame)
        {
            var trackNumber = reader.ReadVint(keepMarker: false, out _);
            var timestamp = clusterTimestamp + BinaryPrimitives.ReadInt16BigEndian(reader.ReadBytes(2));
            var flags = reader.ReadByte();

            var sizes = ReadLaceSizes(element, lacing: (flags >> 1) & 0b11);
            var position = reader.Position;

            for (int i = 0; i < sizes.Length; i++)
            {
                if (sizes[i] < 0 || sizes[i] > element.End - position || sizes[i] > int.MaxValue)
                {
                    throw new InvalidDataException("Invalid frame size in a Matroska block");
                }

                blocks.Add(new Block(trackNumber, timestamp, i, isKeyFrame ?? (flags & 0x80) != 0, position, (int)sizes[i]));
                position += sizes[i];
            }
        }

        // Several small frames, usually audio, can share one block
        private long[] ReadLaceSizes(EbmlElement element, int lacing)
        {
            const int none = 0, xiph = 1, fixedSize = 2;

            if (lacing == none) return [element.End - reader.Position];

            var sizes = new long[reader.ReadByte() + 1];
            if (lacing == fixedSize)
            {
                Array.Fill(sizes, (element.End - reader.Position) / sizes.Length);
                return sizes;
            }

            long sum = 0;
            for (int i = 0; i < sizes.Length - 1; i++)
            {
                if (lacing == xiph)
                {
                    byte value;
                    do
                    {
                        value = reader.ReadByte();
                        sizes[i] += value;
                    } while (value == 255);
                }
                else
                {
                    // EBML lacing: the first size is absolute, the others are signed differences
                    var value = (long)reader.ReadVint(keepMarker: false, out var length);
                    sizes[i] = i == 0 ? value : sizes[i - 1] + value - ((1L << (7 * length - 1)) - 1);
                }
                sum += sizes[i];
            }

            // The last frame uses the remaining bytes
            sizes[^1] = element.End - reader.Position - sum;
            return sizes;
        }

        // Done at the end, because tracks and time scale may be stored after the clusters
        private MkvFrame[] CreateFrames()
        {
            var tracksByNumber = new Dictionary<ulong, MkvTrack>();
            foreach (var track in tracks) tracksByNumber[track.Number] = track;

            var result = new List<MkvFrame>(blocks.Count);
            foreach (var block in blocks)
            {
                if (!tracksByNumber.TryGetValue(block.TrackNumber, out var track)) continue;

                var timestamp = ToTimeSpan(block.Timestamp) + block.LaceIndex * track.DefaultDuration;
                result.Add(new MkvFrame(track, timestamp, block.IsKeyFrame, block.Position, block.Size));
            }
            blocks.Clear();
            return result.ToArray();
        }

        private static TimeSpan FromNanoseconds(ulong value)
        {
            return TimeSpan.FromTicks((long)(value / NanosecondsPerTimeSpanTick));
        }

        private TimeSpan ToTimeSpan(double value)
        {
            return TimeSpan.FromTicks((long)(value * timestampScale / NanosecondsPerTimeSpanTick));
        }
    }
}
