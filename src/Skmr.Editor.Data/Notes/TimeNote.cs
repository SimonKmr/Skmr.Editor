using System.Text.Json.Serialization;

namespace Skmr.Editor.Data.Notes
{
    [JsonConverter(typeof(JsonStringEnumConverter<NoteColor>))]
    public enum NoteColor { Green, Blue, Orange, Red, Purple, Gray }

    /// <summary>Something the user wrote down about a time in a video or a sound</summary>
    /// <param name="Start">From the beginning of the file</param>
    /// <param name="End">null for a marker, otherwise it is a segment</param>
    /// <param name="Name">Several ones can have the same, they mean the same then</param>
    public record TimeNote(TimeSpan Start, TimeSpan? End, string Name, NoteColor Color)
    {
        /// <summary>A longer explanation, can be empty</summary>
        public string Text { get; init; } = "";

        [JsonIgnore]
        public bool IsSegment => End is not null;
    }
}
