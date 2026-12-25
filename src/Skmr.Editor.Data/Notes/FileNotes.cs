using System.Text.Encodings.Web;
using System.Text.Json;

namespace Skmr.Editor.Data.Notes
{
    /// <summary>What the user wrote down about a file. It is saved next to the file, so that every project can use it.</summary>
    public record FileNotes
    {
        private const string Extension = ".notes.json";

        // It can also be read and changed with a text editor
        private static readonly JsonSerializerOptions options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public static FileNotes Empty { get; } = new();

        /// <summary>They belong to the whole file</summary>
        public IReadOnlyList<string> Tags { get; init; } = [];

        /// <summary>Markers and segments, sorted by their start</summary>
        public IReadOnlyList<TimeNote> Times { get; init; } = [];

        public bool IsEmpty => Tags.Count == 0 && Times.Count == 0;

        /// <param name="segment">Only the ones in it, null for all</param>
        public IEnumerable<TimeNote> GetMarkers(TimeNote? segment = null) => Times.Where(x => !x.IsSegment && (segment is null || x.Start >= segment.Start && x.Start < segment.End));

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
            var content = JsonSerializer.Deserialize<Content>(File.ReadAllText(path)) ?? throw new JsonException();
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
