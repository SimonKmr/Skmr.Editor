using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.Analyzer.Video;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Engine.Video;

namespace Skmr.Editor.Analyzer
{
    /// <summary>Runs several analyzers for a video.</summary>
    public static class VideoAnalyzer
    {
        private static readonly TimeSpan interval = TimeSpan.FromSeconds(0.2);

        // Of the progress, the sound is much faster
        private const double PictureShare = 0.95;

        /// <param name="analyzers">The ones that are not available are ignored</param>
        /// <param name="progress">From 0 to 1</param>
        public static VideoAnalysis Analyze(string path, IEnumerable<AnalyzerInfo> analyzers, IProgress<double>? progress = null, CancellationToken cancellation = default)
        {
            var used = analyzers.Where(x => x.IsAvailable).ToArray();
            IVision[] visions = [.. used.OfType<VisionInfo>().Select(x => x.Create!())];
            IMeasurement[] measurements = [.. used.OfType<MeasurementInfo>().Select(x => x.Create())];
            var hasSound = used.OfType<SoundMeasurementInfo>().Any();
            var share = hasSound ? PictureShare : 1;
            var pictures = FeatureExtractor.Analyze(VideoFile.Open(path), visions, measurements, interval, PartialProgress.Create(progress, 0, share), cancellation);
            return hasSound ? AnalyzeSound(pictures, path, used, PartialProgress.Create(progress, share, 1), cancellation) : pictures;
        }

        /// <summary>Adds the sound to an analysis and keeps everything that was found in the pictures.</summary>
        /// <param name="analyzers">The ones for pictures are ignored</param>
        /// <inheritdoc cref="Analyze"/>
        public static VideoAnalysis AnalyzeSound(VideoAnalysis analysis, string path, IEnumerable<AnalyzerInfo> analyzers, IProgress<double>? progress = null, CancellationToken cancellation = default)
            => SoundExtractor.Analyze(analysis, path, [.. analyzers.OfType<SoundMeasurementInfo>().Select(x => x.Create())], progress, cancellation);

        private class PartialProgress(IProgress<double> whole, double start, double end) : IProgress<double>
        {
            public static PartialProgress? Create(IProgress<double>? whole, double start, double end) => whole is null ? null : new(whole, start, end);

            public void Report(double value) => whole.Report(start + (end - start) * value);
        }
    }
}
