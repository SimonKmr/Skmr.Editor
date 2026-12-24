using System.Text.Json;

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

        public void Save(string path)
        {
            using var stream = File.Create(path);
            JsonSerializer.Serialize(stream, this);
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
