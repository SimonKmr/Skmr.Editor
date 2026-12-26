using System.Text.Json.Serialization;

namespace Skmr.Editor.Data.Analysis
{
    [JsonConverter(typeof(JsonStringEnumConverter<DataKind>))]
    public enum DataKind
    {
        /// <summary>Things at a position in the picture, see <see cref="Feature"/></summary>
        Feature,

        /// <summary>One number for every picture, see <see cref="FrameInfo.Measurements"/></summary>
        Measurement,

        /// <summary>What the user wrote down about the whole file, see <see cref="Notes.FileNotes"/>. All of them are 1 or 0</summary>
        Tag,

        /// <summary>The picture that is visible at a marker</summary>
        Marker,

        /// <summary>All pictures of a segment</summary>
        Segment,
    }

    /// <summary>Something the analyzer searches for, or that the user wrote down</summary>
    public record DataInfo(string Name, DataKind Kind)
    {
        /// <summary>The name in rule files, such as Track::Motion</summary>
        public string FullName => GetPrefix(Kind) + Name;

        /// <summary>A number for every picture, as it is written in rule files</summary>
        [JsonIgnore]
        public string Expression => Kind == DataKind.Feature ? $"count({FullName})" : FullName;

        /// <summary>It comes from the user and not from the analyzer</summary>
        public bool IsNote => Kind is DataKind.Tag or DataKind.Marker or DataKind.Segment;

        private static string GetPrefix(DataKind kind) => kind == DataKind.Measurement ? "Track::" : $"{kind}::";

        /// <returns>What a name in a rule file means, even if no file contains it. null if it is not a note</returns>
        public static DataInfo? FindNote(string fullName)
        {
            foreach (var kind in (DataKind[])[DataKind.Tag, DataKind.Marker, DataKind.Segment])
            {
                var prefix = GetPrefix(kind);
                if (fullName.StartsWith(prefix, StringComparison.Ordinal)) return new DataInfo(fullName[prefix.Length..], kind);
            }
            return null;
        }
    }
}
