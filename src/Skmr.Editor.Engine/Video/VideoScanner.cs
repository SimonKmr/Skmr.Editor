namespace Skmr.Editor.Engine.Video
{
    /// <summary>
    /// Goes through a video once and passes its pictures to all processors.
    /// </summary>
    public class VideoScanner(VideoFile file)
    {
        /// <summary>Can not be changed while scanning. All of them share the decoded pictures.</summary>
        public IList<IFrameProcessor> Processors { get; } = [];

        /// <summary>Time between two pictures, zero for every picture of the video</summary>
        public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(0.2);

        /// <param name="progress">From 0 to 1</param>
        public void Scan(IProgress<double>? progress = null, CancellationToken cancellation = default)
        {
            using var reader = new VideoReader(file);
            var (last, next) = (TimeSpan.Zero, TimeSpan.Zero);

            for (int i = 0; i < file.FrameCount; i++)
            {
                var time = file.GetTime(i);
                if (time < next) continue;

                cancellation.ThrowIfCancellationRequested();
                if (i > 0) RepeatUntil(i - 1, time);
                if (!reader.TryRead(i, out var picture)) break;

                // Damaged frames are left out
                i = reader.CurrentIndex;
                time = file.GetTime(i);

                var image = picture.ToFrame(file.ColorFormat);
                foreach (var processor in Processors) processor.Process(image, time);
                last = time;

                // Along a fixed grid, so that rounded times do not add up
                if (Interval > TimeSpan.Zero) next = Interval * (Math.Floor((time + VideoFile.TimeTolerance) / Interval) + 1) - VideoFile.TimeTolerance;
                progress?.Report((i + 1) / (double)file.FrameCount);
            }
            RepeatUntil(file.FrameCount - 1, file.Duration);
            progress?.Report(1);

            // Files with a variable frame rate, such as recordings of a screen, do not contain pictures while nothing changes.
            // What is visible is then passed on again, otherwise nobody would know that it stands still.
            void RepeatUntil(int index, TimeSpan end)
            {
                if (Interval <= TimeSpan.Zero || end - last < 2 * Interval - VideoFile.TimeTolerance) return;
                if (!reader.TryRead(index, out var picture) || reader.CurrentIndex != index) return;

                var image = picture.ToFrame(file.ColorFormat);
                for (var time = next + VideoFile.TimeTolerance; time <= end - Interval; time += Interval)
                {
                    cancellation.ThrowIfCancellationRequested();
                    foreach (var processor in Processors) processor.Process(image, time);
                }
            }
        }
    }
}
