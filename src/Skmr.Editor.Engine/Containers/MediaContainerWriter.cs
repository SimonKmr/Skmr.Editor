using Skmr.Editor.Engine.Containers.Formats;

namespace Skmr.Editor.Engine.Containers
{
    /// <summary>
    /// Stores video and audio in the order of their time, independent of the order in which they are written.
    /// Frames stay in memory until the other track reaches the same time. Writing both tracks
    /// alternately therefore needs the least memory.
    /// </summary>
    public abstract class MediaContainerWriter : VideoContainerWriter, IMediaContainerWriter
    {
        /// <param name="Time">Frame number for video, samples for audio</param>
        protected readonly record struct Packet(bool IsVideo, long Time, byte[] Data, bool IsKeyFrame);

        private readonly Queue<Packet> videoPackets = new();
        private readonly Queue<Packet> audioPackets = new();
        private bool hasVideo;
        private bool isStarted;

        protected IVideoFormat Video { get; }
        protected IAudioFormat? Audio { get; }
        protected override bool CanReorderFrames => Video.CanReorderFrames;

        /// <summary>Samples per channel that were written so far</summary>
        protected long AudioLength { get; private set; }

        protected MediaContainerWriter(
            Stream stream, int width, int height, int fpsNumerator, int fpsDenominator,
            IVideoFormat? video, IAudioFormat? audio)
            : base(stream, width, height, fpsNumerator, fpsDenominator)
        {
            Video = video ?? new Av1Format();
            Audio = audio;
        }

        public void WriteAudio(ReadOnlySpan<byte> data)
        {
            ThrowIfDisposed();
            if (Audio is null) throw new InvalidOperationException("The file was created without an audio track");
            if (data.IsEmpty) throw new ArgumentException("The audio frame is empty", nameof(data));

            var duration = Audio.GetDuration(data);
            audioPackets.Enqueue(new Packet(false, AudioLength, data.ToArray(), true));
            AudioLength += duration;
            StorePackets(isComplete: false);
        }

        protected override void AppendFrame(long timestamp, ReadOnlySpan<byte> data)
        {
            var sample = Video.Read(data);
            if (!hasVideo && !sample.IsKeyFrame)
            {
                throw new InvalidDataException("The first frame has to be a key frame");
            }

            hasVideo = true;
            videoPackets.Enqueue(new Packet(true, timestamp, sample.Data, sample.IsKeyFrame));
            StorePackets(isComplete: false);
        }

        protected sealed override void Complete()
        {
            if (!hasVideo) return;

            StorePackets(isComplete: true);
            WriteEnd();
        }

        /// <summary>Called before the first packet</summary>
        protected abstract void WriteStart();

        protected abstract void WritePacket(Packet packet);

        /// <summary>Called after the last packet</summary>
        protected abstract void WriteEnd();

        private void StorePackets(bool isComplete)
        {
            while (videoPackets.Count + audioPackets.Count > 0)
            {
                // An empty track could still receive an earlier frame
                var isWaiting = videoPackets.Count == 0 || (Audio is not null && audioPackets.Count == 0);
                if (isWaiting && !isComplete) return;

                if (!isStarted)
                {
                    WriteStart();
                    isStarted = true;
                }
                WritePacket((IsVideoNext() ? videoPackets : audioPackets).Dequeue());
            }
        }

        private bool IsVideoNext()
        {
            if (videoPackets.Count == 0) return false;
            if (audioPackets.Count == 0) return true;

            var videoTime = (double)videoPackets.Peek().Time * FpsDenominator / FpsNumerator;
            var audioTime = (double)(audioPackets.Peek().Time - Audio!.Delay) / Audio.SampleRate;
            return videoTime <= audioTime;
        }
    }
}
