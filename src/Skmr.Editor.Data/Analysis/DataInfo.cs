using System.Globalization;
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
        /// <summary>Index of the sound in the file that was measured, 0 for the first one and for everything else</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int SoundTrack { get; init; }

        /// <summary>The number is part of the name. Names of sounds can change, and rules would not work anymore.</summary>
        /// <param name="track">Index of the sound in the file</param>
        public static DataInfo CreateSound(string measurement, int track) => new(track == 0 ? measurement : $"{measurement}{GetSuffix(track)}", DataKind.Measurement) { SoundTrack = track };

        /// <summary>What was measured, without the number of the sound</summary>
        [JsonIgnore]
        public string Measurement => SoundTrack > 0 && Name.EndsWith(GetSuffix(SoundTrack), StringComparison.Ordinal) ? Name[..^GetSuffix(SoundTrack).Length] : Name;

        private static string GetSuffix(int track) => $"_{track + 1}";

        /// <summary>The name in rule files, such as Track::Motion</summary>
        public string FullName => GetPrefix(Kind) + Name;

        /// <summary>A number for every picture, as it is written in rule files</summary>
        [JsonIgnore]
        public string Expression => Kind == DataKind.Feature ? $"count({FullName})" : FullName;

        /// <summary>It comes from the user and not from the analyzer</summary>
        public bool IsNote => Kind is DataKind.Tag or DataKind.Marker or DataKind.Segment;

        private static string GetPrefix(DataKind kind) => kind == DataKind.Measurement ? "Track::" : $"{kind}::";

        /// <param name="data">What is known</param>
        /// <returns>For a name in a rule file such as Track::Loudness_2 if Track::Loudness is known, even if no video has a second sound. null for everything else</returns>
        public static DataInfo? FindSound(string fullName, IEnumerable<DataInfo> data)
        {
            var end = fullName.LastIndexOf('_');
            if (end < 0 || !int.TryParse(fullName.AsSpan(end + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 2) return null;
            return data.FirstOrDefault(x => x is { Kind: DataKind.Measurement, SoundTrack: 0 } && x.FullName == fullName[..end]) is { } first
                && CreateSound(first.Name, number - 1) is var sound && sound.FullName == fullName ? sound : null;
        }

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
