using Skmr.Editor.Data.Analysis;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Skmr.Editor.Data.Notes
{
    /// <summary>What the user wrote down about a file. It is saved next to the file, so that every project can use it.</summary>
    public record FileNotes
    {
        private const string Extension = ".notes.json";

        // It can also be read and changed with a text editor
        private static readonly JsonSerializerOptions options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public static FileNotes Empty { get; } = new();

        /// <summary>They belong to the whole file</summary>
        public IReadOnlyList<string> Tags { get; init; } = [];

        /// <summary>Markers and segments, sorted by their start</summary>
        public IReadOnlyList<TimeNote> Times { get; init; } = [];

        public bool IsEmpty => Tags.Count == 0 && Times.Count == 0;

        /// <param name="segment">Only the ones in it, null for all</param>
        public IEnumerable<TimeNote> GetMarkers(TimeNote? segment = null) => Times.Where(x => !x.IsSegment && (segment is null || x.Start >= segment.Start && x.Start < segment.End));

        #region Rules

        /// <returns>As it is written in a rule file, which has no spaces in its names</returns>
        public static string GetRuleName(string name)
        {
            var result = string.Concat(name.Select(x => char.IsLetterOrDigit(x) ? x : '_'));
            return result == "" || char.IsDigit(result[0]) ? "_" + result : result;
        }

        private static DataInfo GetInfo(TimeNote note) => new(GetRuleName(note.Name), note.IsSegment ? DataKind.Segment : DataKind.Marker);

        /// <summary>What can be used in rules, every name once</summary>
        public IEnumerable<DataInfo> GetData() => Tags.Select(x => new DataInfo(GetRuleName(x), DataKind.Tag)).Concat(Times.Where(x => x.Name != "").Select(GetInfo).OrderBy(x => x.Kind))
            .DistinctBy(x => x.FullName, StringComparer.OrdinalIgnoreCase);

        /// <returns>1 for every picture to which it applies, otherwise 0</returns>
        internal IReadOnlyList<float?> GetValues(DataInfo info, IReadOnlyList<FrameInfo> frames)
        {
            bool IsSame(DataInfo other) => other.Kind == info.Kind && string.Equals(other.Name, info.Name, StringComparison.OrdinalIgnoreCase);

            var values = new float?[frames.Count];
            Array.Fill(values, info.Kind == DataKind.Tag && GetData().Any(IsSame) ? 1 : 0);
            if (frames.Count == 0) return values;
            foreach (var note in Times.Where(x => IsSame(GetInfo(x))))
            {
                // A marker, and a segment between two pictures, belong to the one that is visible
                var next = FindNext(frames, note.Start);
                var isBetween = next == frames.Count || note.End is not TimeSpan end || frames[next].Time >= end;
                // Exactly at a picture it is this one
                if (isBetween && (next == frames.Count || frames[next].Time > note.Start + tolerance)) next--;
                values[Math.Max(0, next)] = 1;
                for (int i = next + 1; i < frames.Count && frames[i].Time < note.End; i++) values[i] = 1;
            }
            return values;
        }

        // The playhead can be slightly earlier than the picture it shows
        private static readonly TimeSpan tolerance = TimeSpan.FromMilliseconds(1);

        /// <returns>Index of the first picture that is not earlier</returns>
        private static int FindNext(IReadOnlyList<FrameInfo> frames, TimeSpan time)
        {
            time -= tolerance;
            var (low, high) = (0, frames.Count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (frames[middle].Time < time) low = middle + 1;
                else high = middle;
            }
            return low;
        }

        #endregion

        /// <summary>Where the notes of a file are saved, next to the file</summary>
        public static string GetPath(string file) => file + Extension;

        /// <returns>The file to which the notes belong, null if the path is something else</returns>
        public static string? GetFile(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? path[..^Extension.Length] : null;

        /// <summary>Names are the same if only the case is different</summary>
        public static StringComparer NameComparer => StringComparer.CurrentCultureIgnoreCase;

        /// <summary>An existing file is only replaced when the new one is complete. Without notes there is no file.</summary>
        /// <param name="file">The one to which they belong</param>
        public void Save(string file)
        {
            var path = GetPath(file);
            if (IsEmpty)
            {
                File.Delete(path);
                return;
            }
            var temporary = path + ".part";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Content(Tags, Times), options));
            File.Move(temporary, path, true);
        }

        /// <param name="file">The one to which they belong</param>
        /// <exception cref="JsonException">It contains something else</exception>
        public static FileNotes Load(string file)
        {
            var path = GetPath(file);
            if (!File.Exists(path)) return Empty;
            var content = JsonSerializer.Deserialize<Content>(File.ReadAllText(path), options);
            // Otherwise the next edit would replace something that is not understood
            if (content is null or { Tags: null, Times: null }) throw new JsonException();
            // Other programs can leave parts out or write them in another order
            return new()
            {
                Tags = [.. (content.Tags ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(NameComparer)],
                Times = [.. (content.Times ?? []).Where(x => x is not null).Select(Repair).OrderBy(x => x.Start)],
            };
        }

        private static TimeNote Repair(TimeNote note)
        {
            var start = note.Start < TimeSpan.Zero ? TimeSpan.Zero : note.Start;
            return note with
            {
                Start = start,
                End = note.End < start ? start : note.End,
                Name = note.Name ?? "",
                Text = note.Text ?? "",
                Color = Enum.IsDefined(note.Color) ? note.Color : default,
            };
        }

        private record Content(IReadOnlyList<string>? Tags, IReadOnlyList<TimeNote>? Times);
    }
}
