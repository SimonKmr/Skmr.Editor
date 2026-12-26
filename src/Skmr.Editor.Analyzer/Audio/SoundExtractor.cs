using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Engine.Audio;

namespace Skmr.Editor.Analyzer.Audio
{
    /// <summary>Adds measurements of the sound to the analysis of the pictures.</summary>
    public static class SoundExtractor
    {
        // Pictures can be missing for a long time in damaged files
        private static readonly TimeSpan maximumPart = TimeSpan.FromSeconds(10);

        /// <summary>The values are unknown if the format of the sound is not supported.</summary>
        /// <inheritdoc cref="Analyze(VideoAnalysis, AudioFile?, IReadOnlyList{ISoundMeasurement}, IProgress{double}?, CancellationToken, int)"/>
        public static VideoAnalysis Analyze(VideoAnalysis analysis, string path, IReadOnlyList<ISoundMeasurement> measurements,
            IProgress<double>? progress = null, CancellationToken cancellation = default, int track = 0)
        {
            try
            {
                return Analyze(analysis, AudioFile.Open(path, track), measurements, progress, cancellation, track);
            }
            catch (Exception e) when (e is NotSupportedException or InvalidDataException)
            {
                return Analyze(analysis, (AudioFile?)null, measurements, progress, cancellation, track);
            }
        }

        /// <param name="analysis">Every one of its pictures gets the values of the sound that begins with it</param>
        /// <param name="file">null if the sound can not be read. Its values are unknown then, in contrast to a video without sound, which is silent</param>
        /// <param name="progress">From 0 to 1</param>
        /// <param name="track">Index of the sound in the file</param>
        public static VideoAnalysis Analyze(VideoAnalysis analysis, AudioFile? file, IReadOnlyList<ISoundMeasurement> measurements,
            IProgress<double>? progress = null, CancellationToken cancellation = default, int track = 0)
        {
            var frames = analysis.Frames.ToArray();
            using var reader = file is null ? null : new AudioReader(file);
            var infos = measurements.Select(x => DataInfo.CreateSound(x.Name, track)).ToArray();
            var samples = Array.Empty<float>();
            for (int i = 0; i < frames.Length && reader is not null; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var start = frames[i].Time;
                var end = i + 1 < frames.Length ? frames[i + 1].Time : start + analysis.Interval;
                if (end - start > maximumPart) end = start + maximumPart;
                // There is only silence behind the end
                if (end > analysis.Duration && start < analysis.Duration) end = analysis.Duration;

                var position = ToPosition(start);
                var length = (int)Math.Max(0, ToPosition(end) - position) * AudioMixer.Channels;
                if (samples.Length < length) samples = new float[length];
                var part = samples.AsSpan(0, length);
                reader.Read(position, part);

                var values = new Dictionary<string, float>(frames[i].Measurements);
                for (int j = 0; j < infos.Length; j++)
                {
                    if (measurements[j].Measure(part) is float value) values[infos[j].Name] = value;
                }
                frames[i] = frames[i] with { Measurements = values };
                progress?.Report((i + 1) / (double)frames.Length);
            }
            return analysis with
            {
                Frames = frames,
                Data = [.. analysis.Data.Union(infos)],
            };
        }

        private static long ToPosition(TimeSpan time) => (long)Math.Round(time.TotalSeconds * AudioMixer.SampleRate);
    }
}
