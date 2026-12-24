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
    }

    /// <summary>Something the analyzer searches for</summary>
    public record DataInfo(string Name, DataKind Kind)
    {
        /// <summary>The name in rule files, such as Track::Motion</summary>
        public string FullName => (Kind == DataKind.Feature ? "Feature::" : "Track::") + Name;
    }
}
