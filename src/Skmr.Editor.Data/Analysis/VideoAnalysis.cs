using Skmr.Editor.Data.Notes;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Skmr.Editor.Data.Analysis
{
    /// <summary>
    /// The features of a whole video. Finding them takes long, therefore the result can be saved
    /// and evaluated as often as needed.
    /// </summary>
    /// <param name="Interval">Time between two frames</param>
    /// <param name="Duration">Length of the video</param>
    public record VideoAnalysis(TimeSpan Interval, TimeSpan Duration, IReadOnlyList<FrameInfo> Frames)
    {
        /// <summary>What was searched for, even if nothing was found</summary>
        public IReadOnlyList<DataInfo> Data { get; init; } = [];

        /// <summary>Names of all sounds in the video, empty ones for those without a name. null if only the first one was measured, by an older version</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? SoundTracks { get; init; }

        /// <summary>What the user wrote down about the video. It has its own file, and changes without another analysis</summary>
        [JsonIgnore]
        public FileNotes Notes { get; init; } = FileNotes.Empty;

        private const string Extension = ".analysis.json";

        /// <summary>Where the analysis of a video is saved, next to the video</summary>
        public static string GetPath(string videoPath) => videoPath + Extension;

        /// <returns>The video to which the analysis belongs, null if the path is something else</returns>
        public static string? GetVideo(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? path[..^Extension.Length] : null;

        /// <returns>One value for every frame: a measurement, or how many features are visible. null if it is unknown</returns>
        public IReadOnlyList<float?> GetValues(DataInfo info) => info.IsNote ? Notes.GetValues(info, Frames)
            : info.Kind == DataKind.Feature
            ? Frames.Select(x => (float?)x.Features.Count(y => y.Name == info.Name)).ToArray()
            : Frames.Select(x => x.Measurements.TryGetValue(info.Name, out var value) ? value : (float?)null).ToArray();

        /// <summary>An existing file is only replaced when the new one is complete.</summary>
        public void Save(string path)
        {
            var temporary = path + ".part";
            using (var stream = File.Create(temporary)) JsonSerializer.Serialize(stream, this);
            File.Move(temporary, path, true);
        }

        public static VideoAnalysis Load(string path)
        {
            using var stream = File.OpenRead(path);
            var analysis = JsonSerializer.Deserialize<VideoAnalysis>(stream) ?? throw new InvalidDataException("The file does not contain an analysis");
            return analysis.Data.Count > 0 ? analysis : analysis with { Data = GetFoundData(analysis.Frames) };
        }

        // Older files do not contain what was searched for, only what was found
        private static DataInfo[] GetFoundData(IReadOnlyList<FrameInfo> frames) =>
        [
            .. frames.SelectMany(x => x.Features).Select(x => x.Name).Distinct().Select(x => new DataInfo(x, DataKind.Feature)),
            .. frames.SelectMany(x => x.Measurements.Keys).Distinct().Select(x => new DataInfo(x, DataKind.Measurement)),
        ];
    }
}
