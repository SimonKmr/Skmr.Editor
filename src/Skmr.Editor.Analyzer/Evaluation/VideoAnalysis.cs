using System.Text.Json;

namespace Skmr.Editor.Analyzer.Evaluation
{
    /// <summary>
    /// The features of a whole video. Finding them takes long, therefore the result can be saved
    /// and evaluated by the <see cref="Director"/> as often as needed.
    /// </summary>
    /// <param name="Interval">Time between two frames</param>
    /// <param name="Duration">Length of the video</param>
    public record VideoAnalysis(TimeSpan Interval, TimeSpan Duration, IReadOnlyList<FrameInfo> Frames)
    {
        public void Save(string path)
        {
            using var stream = File.Create(path);
            JsonSerializer.Serialize(stream, this);
        }

        public static VideoAnalysis Load(string path)
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<VideoAnalysis>(stream) ?? throw new InvalidDataException("The file does not contain an analysis");
        }
    }
}
