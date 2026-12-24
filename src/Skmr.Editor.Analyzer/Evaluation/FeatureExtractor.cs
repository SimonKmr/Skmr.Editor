using Skmr.Editor.Analyzer.ComputerVision;
using Skmr.Editor.Data;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.Engine.Video;

namespace Skmr.Editor.Analyzer.Evaluation
{
    /// <summary>
    /// Hooks into the engine and collects the features and measurements of every picture that it supplies.
    /// </summary>
    public class FeatureExtractor(IReadOnlyList<IVision> visions, IReadOnlyList<IMeasurement> measurements) : IFrameProcessor
    {
        private readonly List<FrameInfo> frames = [];

        public IReadOnlyList<FrameInfo> Frames => frames;

        public void Process(Frame<RGB> image, TimeSpan time)
        {
            var values = new Dictionary<string, float>();
            foreach (var measurement in measurements)
            {
                if (measurement.Measure(image) is float value) values[measurement.Name] = value;
            }
            frames.Add(new FrameInfo(time, visions.SelectMany(x => x.Detect(image)).ToArray(), values));
        }

        /// <param name="interval">Time between two analyzed pictures</param>
        /// <param name="progress">From 0 to 1</param>
        public static VideoAnalysis Analyze(VideoFile file, IReadOnlyList<IVision> visions, IReadOnlyList<IMeasurement> measurements,
            TimeSpan interval, IProgress<double>? progress = null, CancellationToken cancellation = default)
        {
            var extractor = new FeatureExtractor(visions, measurements);
            new VideoScanner(file) { Interval = interval, Processors = { extractor } }.Scan(progress, cancellation);

            var frameDuration = TimeSpan.FromSeconds(1 / file.FrameRate);
            return new VideoAnalysis(interval > frameDuration ? interval : frameDuration, file.Duration, extractor.Frames)
            {
                Data =
                [
                    .. visions.SelectMany(x => x.FeatureNames).Distinct().Select(x => new DataInfo(x, DataKind.Feature)),
                    .. measurements.Select(x => new DataInfo(x.Name, DataKind.Measurement)),
                ],
            };
        }
    }
}
