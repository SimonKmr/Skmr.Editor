namespace Skmr.Editor.Engine.Containers
{
    /// <summary>
    /// Shared parts of the container writers. Dispose completes the file and closes the stream.
    /// </summary>
    public abstract class VideoContainerWriter : IVideoContainerWriter
    {
        private readonly HashSet<long> timestamps = new();
        private long? firstTimestamp;
        private bool isDisposed;

        protected Stream Stream { get; }
        protected ushort Width { get; }
        protected ushort Height { get; }
        protected uint FpsNumerator { get; }
        protected uint FpsDenominator { get; }

        /// <summary>
        /// Highest timestamp so far, relative to the first frame. -1 without frames.
        /// </summary>
        protected long LastTimestamp { get; private set; } = -1;

        /// <summary>
        /// True if frames can be written in a different order than they are displayed.
        /// </summary>
        protected virtual bool CanReorderFrames => false;

        protected VideoContainerWriter(Stream stream, int width, int height, int fpsNumerator, int fpsDenominator)
        {
            ArgumentNullException.ThrowIfNull(stream);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(width, ushort.MaxValue);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(height, ushort.MaxValue);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fpsNumerator);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fpsDenominator);

            // Sizes and frame counts are only known at the end and are filled in afterwards
            if (!stream.CanSeek)
            {
                throw new ArgumentException("The stream has to be seekable", nameof(stream));
            }

            Stream = stream;
            Width = (ushort)width;
            Height = (ushort)height;
            FpsNumerator = (uint)fpsNumerator;
            FpsDenominator = (uint)fpsDenominator;
        }

        public void WriteFrame(long timestamp, ReadOnlySpan<byte> data)
        {
            ThrowIfDisposed();

            var relative = timestamp - (firstTimestamp ?? timestamp);
            if (CanReorderFrames ? relative < 0 || timestamps.Contains(relative) : relative <= LastTimestamp)
            {
                throw new ArgumentException(
                    CanReorderFrames
                        ? "The timestamp is already used or before the first frame"
                        : "Frames have to be written in ascending order",
                    nameof(timestamp));
            }

            AppendFrame(relative, data);

            firstTimestamp ??= timestamp;
            if (CanReorderFrames) timestamps.Add(relative);
            LastTimestamp = Math.Max(LastTimestamp, relative);
        }

        protected void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(isDisposed, this);

        protected abstract void AppendFrame(long timestamp, ReadOnlySpan<byte> data);

        /// <summary>
        /// Writes everything that is only known after the last frame.
        /// </summary>
        protected abstract void Complete();

        public void Dispose()
        {
            if (isDisposed) return;
            isDisposed = true;

            try
            {
                Complete();
            }
            finally
            {
                Stream.Dispose();
                GC.SuppressFinalize(this);
            }
        }
    }
}
