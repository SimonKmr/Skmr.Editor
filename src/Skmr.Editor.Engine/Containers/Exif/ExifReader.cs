using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Skmr.Editor.Engine.Containers.Exif
{
    /// <summary>What a camera writes into a photo. Everything is null if the file does not contain it.</summary>
    public record ExifInfo
    {
        public RecordingInfo Recording { get; init; } = new();
        public string? Lens { get; init; }

        /// <summary>In seconds</summary>
        public double? ExposureTime { get; init; }
        public double? Aperture { get; init; }
        public int? Iso { get; init; }

        /// <summary>In millimeters, and the one that has the same field of view with a sensor of 35 mm</summary>
        public double? FocalLength { get; init; }
        public int? EquivalentFocalLength { get; init; }
    }

    /// <summary>Reads the EXIF data of JPEG, PNG and WebP pictures.</summary>
    public static class ExifReader
    {
        //https://www.cipa.jp/std/documents/e/DC-008-Translation-2019-E.pdf
        private const int MaximumSize = 1 << 24;

        private enum Tag : ushort
        {
            GpsLatitudeRef = 1, GpsLatitude = 2, GpsLongitudeRef = 3, GpsLongitude = 4,
            Make = 0x010F, Model = 0x0110, Software = 0x0131, Date = 0x0132,
            ExposureTime = 0x829A, Aperture = 0x829D, ExifDirectory = 0x8769, GpsDirectory = 0x8825, Iso = 0x8827,
            OriginalDate = 0x9003, OriginalTimeZone = 0x9011, FocalLength = 0x920A, EquivalentFocalLength = 0xA405, Lens = 0xA434,
        }

        /// <returns>null if the picture has no EXIF data, or if it is damaged</returns>
        public static ExifInfo? Read(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try
            {
                return Find(stream) is byte[] data ? Parse(data) : null;
            }
            catch (Exception e) when (e is EndOfStreamException or ArgumentException or IndexOutOfRangeException or OverflowException)
            {
                // The picture itself can be complete
                return null;
            }
        }

        #region File

        private static byte[]? Find(Stream stream)
        {
            var start = new byte[12];
            if (stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length) return null;

            if (start[0] == 0xFF && start[1] == 0xD8) return FindInJpeg(stream);
            if (start.AsSpan(0, 4).SequenceEqual("RIFF"u8) && start.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return FindInWebp(stream);
            if (start.AsSpan(1, 3).SequenceEqual("PNG"u8)) return FindInPng(stream);
            return null;
        }

        private static byte[]? FindInJpeg(Stream stream)
        {
            const byte app1 = 0xE1, startOfScan = 0xDA;
            var header = new byte[2];
            stream.Position = 2;
            while (true)
            {
                if (stream.ReadByte() != 0xFF) return null;
                int marker;
                do marker = stream.ReadByte();
                while (marker == 0xFF); // can be repeated to fill space
                if (marker is startOfScan or < 0) return null;

                var end = stream.Position;
                stream.ReadExactly(header);
                end += BinaryPrimitives.ReadUInt16BigEndian(header);
                if (end < stream.Position) return null;
                if (marker == app1 && ReadBytes(stream, end - stream.Position) is var data && data.AsSpan().StartsWith("Exif\0\0"u8)) return data[6..];
                stream.Position = end;
            }
        }

        private static byte[]? FindInPng(Stream stream)
        {
            const int checksum = 4;
            var header = new byte[8];
            stream.Position = 8;
            while (stream.Position + header.Length <= stream.Length)
            {
                stream.ReadExactly(header);
                var size = BinaryPrimitives.ReadUInt32BigEndian(header);
                if (header.AsSpan(4).SequenceEqual("eXIf"u8)) return ReadBytes(stream, size);
                stream.Position += size + checksum;
            }
            return null;
        }

        private static byte[]? FindInWebp(Stream stream)
        {
            var header = new byte[8];
            while (stream.Position + header.Length <= stream.Length)
            {
                stream.ReadExactly(header);
                var size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                if (header.AsSpan(0, 4).SequenceEqual("EXIF"u8))
                {
                    var data = ReadBytes(stream, size);
                    // Some programs keep the header of JPEG files
                    return data.AsSpan().StartsWith("Exif\0\0"u8) ? data[6..] : data;
                }
                stream.Position += size + (size & 1);
            }
            return null;
        }

        private static byte[] ReadBytes(Stream stream, long count)
        {
            if (count < 0 || count > MaximumSize) throw new EndOfStreamException();
            var data = new byte[count];
            stream.ReadExactly(data);
            return data;
        }

        #endregion

        #region Data

        private static ExifInfo? Parse(byte[] data)
        {
            var reader = new TiffReader(data);
            var main = reader.ReadDirectory(reader.ReadUInt32(4));
            var exif = reader.GetNumber(main, Tag.ExifDirectory) is double x ? reader.ReadDirectory((uint)x) : [];
            var gps = reader.GetNumber(main, Tag.GpsDirectory) is double y ? reader.ReadDirectory((uint)y) : [];

            return new ExifInfo
            {
                Recording = new RecordingInfo
                {
                    Date = GetDate(reader.GetText(exif, Tag.OriginalDate) ?? reader.GetText(main, Tag.Date), reader.GetText(exif, Tag.OriginalTimeZone)),
                    Device = RecordingInfo.GetDevice(reader.GetText(main, Tag.Make), reader.GetText(main, Tag.Model)),
                    Software = RecordingInfo.GetSoftware(reader.GetText(main, Tag.Software), reader.GetText(main, Tag.Model)),
                    Position = GetPosition(reader, gps),
                },
                Lens = reader.GetText(exif, Tag.Lens),
                ExposureTime = GetPositive(reader.GetNumber(exif, Tag.ExposureTime)),
                Aperture = GetPositive(reader.GetNumber(exif, Tag.Aperture)),
                Iso = (int?)GetPositive(reader.GetNumber(exif, Tag.Iso)),
                FocalLength = GetPositive(reader.GetNumber(exif, Tag.FocalLength)),
                EquivalentFocalLength = (int?)GetPositive(reader.GetNumber(exif, Tag.EquivalentFocalLength)),
            };
        }

        // Unknown values are 0, or a division by 0
        private static double? GetPositive(double? value) => value > 0 && double.IsFinite(value.Value) ? value : null;

        private static DateTimeOffset? GetDate(string? text, string? timeZone)
        {
            if (!DateTime.TryParseExact(text, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
            var offset = TimeSpan.Zero;
            var hasZone = timeZone?.Length == 6 && TimeSpan.TryParseExact(timeZone[1..], @"hh\:mm", CultureInfo.InvariantCulture, out offset) && offset.TotalHours <= 14;
            // Dates at the limits can not be converted
            if (date.Year is < 1800 or > 9000) return null;
            return !hasZone ? new DateTimeOffset(date) : new DateTimeOffset(date, timeZone![0] == '-' ? -offset : offset);
        }

        private static GeoPosition? GetPosition(TiffReader reader, Dictionary<Tag, TiffReader.Entry> gps)
        {
            double? GetAngle(Tag tag, Tag direction, string negative)
            {
                // Degrees, minutes and seconds
                if (reader.GetNumbers(gps, tag) is not { Length: 3 } parts) return null;
                var angle = parts[0] + parts[1] / 60 + parts[2] / 3600;
                return !double.IsFinite(angle) ? null : reader.GetText(gps, direction) == negative ? -angle : angle;
            }
            return GetAngle(Tag.GpsLatitude, Tag.GpsLatitudeRef, "S") is double latitude && GetAngle(Tag.GpsLongitude, Tag.GpsLongitudeRef, "W") is double longitude
                ? GeoPosition.Create(latitude, longitude) : null;
        }

        /// <summary>The structure of the data, which is the same as in TIFF files</summary>
        private class TiffReader
        {
            public readonly record struct Entry(int Type, int Count, int Position);

            private const int Text = 2, Short = 3, Long = 4, Rational = 5, SignedRational = 10, EntrySize = 12;
            private readonly byte[] data;
            private readonly bool isLittleEndian;

            public TiffReader(byte[] data)
            {
                this.data = data;
                isLittleEndian = data.AsSpan(0, 2).SequenceEqual("II"u8);
            }

            public ushort ReadUInt16(int position)
                => isLittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));

            public uint ReadUInt32(int position)
                => isLittleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));

            public Dictionary<Tag, Entry> ReadDirectory(uint start)
            {
                var result = new Dictionary<Tag, Entry>();
                if (start > data.Length - 2) return result;
                var count = ReadUInt16((int)start);
                for (int i = 0; i < count; i++)
                {
                    var position = (int)start + 2 + i * EntrySize;
                    if (position > data.Length - EntrySize) break;

                    var type = ReadUInt16(position + 2);
                    var values = ReadUInt32(position + 4);
                    var size = values * (type switch { Text => 1L, Short => 2, Long => 4, Rational or SignedRational => 8, _ => 0 });
                    // Small values are stored directly
                    long content = size <= 4 ? position + 8 : ReadUInt32(position + 8);
                    if (size == 0 || content + size > data.Length) continue;
                    result.TryAdd((Tag)ReadUInt16(position), new Entry(type, (int)values, (int)content));
                }
                return result;
            }

            public string? GetText(Dictionary<Tag, Entry> directory, Tag tag)
            {
                if (!directory.TryGetValue(tag, out var entry) || entry.Type != Text) return null;
                var text = Encoding.UTF8.GetString(data, entry.Position, entry.Count);
                return RecordingInfo.Clean(text.Split('\0')[0]);
            }

            public double? GetNumber(Dictionary<Tag, Entry> directory, Tag tag) => GetNumbers(directory, tag) is { Length: > 0 } values ? values[0] : null;

            public double[]? GetNumbers(Dictionary<Tag, Entry> directory, Tag tag)
            {
                // More are not used, and a damaged file could contain very many
                const int maximum = 3;
                if (!directory.TryGetValue(tag, out var entry) || entry.Type == Text) return null;
                var result = new double[Math.Min(entry.Count, maximum)];
                for (int i = 0; i < result.Length; i++)
                {
                    result[i] = entry.Type switch
                    {
                        Short => ReadUInt16(entry.Position + i * 2),
                        Long => ReadUInt32(entry.Position + i * 4),
                        Rational => ReadUInt32(entry.Position + i * 8) / (double)ReadUInt32(entry.Position + i * 8 + 4),
                        _ => (int)ReadUInt32(entry.Position + i * 8) / (double)(int)ReadUInt32(entry.Position + i * 8 + 4),
                    };
                }
                return result;
            }
        }

        #endregion
    }
}
