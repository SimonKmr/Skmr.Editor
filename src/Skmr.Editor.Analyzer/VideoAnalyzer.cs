using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.Analyzer.Video;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Engine.Audio;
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

        /// <summary>Adds all sounds of the video to an analysis and keeps everything that was found in the pictures.</summary>
        /// <param name="analyzers">The ones for pictures are ignored</param>
        /// <inheritdoc cref="Analyze"/>
        public static VideoAnalysis AnalyzeSound(VideoAnalysis analysis, string path, IEnumerable<AnalyzerInfo> analyzers, IProgress<double>? progress = null, CancellationToken cancellation = default)
        {
            var used = analyzers.OfType<SoundMeasurementInfo>().ToArray();
            var names = GetSoundTracks(path);
            // Videos without sound are silent
            var count = Math.Max(1, names.Length);
            analysis = analysis with { SoundTracks = names, Data = [.. analysis.Data.Where(x => x.SoundTrack < count)] };
            for (int i = 0; i < count; i++)
            {
                analysis = SoundExtractor.Analyze(analysis, path, [.. used.Select(x => x.Create())], PartialProgress.Create(progress, i / (double)count, (i + 1) / (double)count), cancellation, i);
            }
            return analysis;
        }

        private static string[] GetSoundTracks(string path)
        {
            try
            {
                return [.. AudioFile.GetTracks(path).Select(x => x.Name)];
            }
            catch (Exception e) when (e is NotSupportedException or InvalidDataException)
            {
                // Its values are unknown
                return [];
            }
        }

        /// <summary>Runs one analyzer for a single picture, to try it out without analyzing the whole video.</summary>
        /// <exception cref="NotSupportedException">It is not available</exception>
        public static FrameInfo Try(string path, AnalyzerInfo analyzer, TimeSpan time)
        {
            if (!analyzer.IsAvailable) throw new NotSupportedException($"{analyzer.Name} is not finished yet");
            var file = VideoFile.Open(path);
            var extractor = new FeatureExtractor(analyzer is VisionInfo vision ? [vision.Create!()] : [], analyzer is MeasurementInfo measurement ? [measurement.Create()] : []);
            // Measurements can compare it with the previous one
            TimeSpan[] times = analyzer is MeasurementInfo && time >= interval ? [time - interval, time] : [time];
            foreach (var current in times)
            {
                if (file.GetFrameIndex(current) is int index) file.TryRead(index, picture => extractor.Process(picture.ToFrame(file.ColorFormat), current));
            }
            var frame = extractor.Frames.Count > 0 ? extractor.Frames[^1] : new FrameInfo(time, [], new Dictionary<string, float>());
            return analyzer is SoundMeasurementInfo ? AnalyzeSound(new VideoAnalysis(interval, file.Duration, [frame]), path, [analyzer]).Frames[0] : frame;
        }

        private class PartialProgress(IProgress<double> whole, double start, double end) : IProgress<double>
        {
            public static PartialProgress? Create(IProgress<double>? whole, double start, double end) => whole is null ? null : new(whole, start, end);

            public void Report(double value) => whole.Report(start + (end - start) * value);
        }
    }
}
