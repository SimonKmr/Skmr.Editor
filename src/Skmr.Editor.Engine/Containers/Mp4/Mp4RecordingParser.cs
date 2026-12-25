using System.Buffers.Binary;
using System.Text;

namespace Skmr.Editor.Engine.Containers.Mp4
{
    /// <summary>
    /// Reads date, device and position from the moov atom. Phones, cameras and other programs use three different places for them.
    /// </summary>
    internal static class Mp4RecordingParser
    {
        //https://developer.apple.com/documentation/quicktime-file-format/metadata_atoms_and_types
        private const string ApplePrefix = "com.apple.quicktime.", AndroidPrefix = "com.android.";
        private const int TextHeader = 4, DataHeader = 8;

        public static RecordingInfo Read(ReadOnlySpan<byte> movie)
        {
            var values = new Dictionary<string, string>();
            ReadMetadata(Mp4MovieParser.Find(movie, "meta"), values);

            var userData = Mp4MovieParser.Find(movie, "udta");
            ReadMetadata(Mp4MovieParser.Find(userData, "meta"), values);
            foreach (var (type, range) in Mp4MovieParser.GetAtoms(userData))
            {
                // Size, language and text
                var content = userData[range];
                if (type[0] != '©' || content.Length < TextHeader) continue;
                var size = BinaryPrimitives.ReadUInt16BigEndian(content);
                if (size <= content.Length - TextHeader) values.TryAdd(type, ReadText(content.Slice(TextHeader, size), BinaryPrimitives.ReadUInt16BigEndian(content[2..])));
            }

            string? Get(params string[] names) => names.Select(x => RecordingInfo.Clean(values.GetValueOrDefault(x))).FirstOrDefault(x => x is not null);

            var model = Get(ApplePrefix + "model", AndroidPrefix + "model", "©mod");
            var software = RecordingInfo.GetSoftware(Get(ApplePrefix + "software", "©swr", "©too"), model);
            if (software is null && Get(AndroidPrefix + "version") is string version) software = "Android " + version;

            return new RecordingInfo
            {
                Date = RecordingInfo.ParseDate(Get(ApplePrefix + "creationdate")) ?? RecordingInfo.ParseDate(Get("©day")) ?? ReadDate(Mp4MovieParser.Find(movie, "mvhd")),
                Title = Get(ApplePrefix + "title", ApplePrefix + "displayname", "©nam"),
                Device = RecordingInfo.GetDevice(Get(ApplePrefix + "make", AndroidPrefix + "manufacturer", "©mak"), model),
                Software = software,
                Position = Get(ApplePrefix + "location.ISO6709", "©xyz") is string position ? GeoPosition.Parse(position) : null,
            };
        }

        // Languages below this number belong to QuickTime, whose texts are not Unicode
        private static string ReadText(ReadOnlySpan<byte> data, int language)
        {
            const int firstIsoLanguage = 0x400;
            const string macRoman = "ÄÅÇÉÑÖÜáàâäãåçéèêëíìîïñóòôöõúùûü†°¢£§•¶ß®©™´¨≠ÆØ∞±≤≥¥µ∂∑∏π∫ªºΩæø¿¡¬√ƒ≈∆«»…\u00A0ÀÃÕŒœ–—“”‘’÷◊ÿŸ⁄€‹›ﬁﬂ‡·‚„‰ÂÊÁËÈÍÎÏÌÓÔ\uF8FFÒÚÛÙıˆ˜¯˘˙˚¸˝˛ˇ";

            // Many programs write Unicode in spite of that
            var text = Encoding.UTF8.GetString(data);
            if (language >= firstIsoLanguage || !text.Contains('\uFFFD')) return text;
            return string.Concat(data.ToArray().Select(x => x < 128 ? (char)x : macRoman[x - 128]));
        }

        // Either with a list of names, or the type of every atom is its name
        private static void ReadMetadata(ReadOnlySpan<byte> metadata, Dictionary<string, string> values)
        {
            // Without version and flags in QuickTime files
            if (Mp4MovieParser.Find(metadata, "hdlr").IsEmpty && metadata.Length >= 4) metadata = metadata[4..];

            var names = ReadNames(Mp4MovieParser.Find(metadata, "keys"));
            var items = Mp4MovieParser.Find(metadata, "ilst");
            foreach (var (type, range) in Mp4MovieParser.GetAtoms(items))
            {
                var name = type;
                if (names.Count > 0)
                {
                    var index = BinaryPrimitives.ReadUInt32BigEndian(Encoding.Latin1.GetBytes(type));
                    if (index == 0 || index > names.Count) continue;
                    name = names[(int)index - 1];
                }

                // Type of the value, language and value
                const int utf8 = 1;
                var data = Mp4MovieParser.Find(items[range], "data");
                if (data.Length < DataHeader || BinaryPrimitives.ReadInt32BigEndian(data) != utf8) continue;
                values.TryAdd(name, Encoding.UTF8.GetString(data[DataHeader..]));
            }
        }

        private static List<string> ReadNames(ReadOnlySpan<byte> keys)
        {
            // Version, flags and number. Every name begins with its size and the kind of name
            const int header = 8;
            var result = new List<string>();
            for (int position = header; position + header <= keys.Length;)
            {
                var size = BinaryPrimitives.ReadUInt32BigEndian(keys[position..]);
                if (size < header || size > keys.Length - position) break;
                result.Add(Encoding.UTF8.GetString(keys.Slice(position + header, (int)size - header)));
                position += (int)size;
            }
            return result;
        }

        private static DateTimeOffset? ReadDate(ReadOnlySpan<byte> movieHeader)
        {
            if (movieHeader.Length < 12) return null;
            var seconds = movieHeader[0] == 1 ? BinaryPrimitives.ReadUInt64BigEndian(movieHeader[4..]) : BinaryPrimitives.ReadUInt32BigEndian(movieHeader[4..]);
            // Devices without a clock begin in 1904 or 1970
            var date = new DateTimeOffset(1904, 1, 1, 0, 0, 0, TimeSpan.Zero);
            if (seconds > (ulong)(DateTimeOffset.MaxValue - date).TotalSeconds - 86400) return null;
            date = date.AddSeconds(seconds);
            return date.Year <= 1970 ? null : date.ToLocalTime();
        }
    }
}
