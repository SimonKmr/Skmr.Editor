using Skmr.Editor.Engine.Bitstreams.AAC;
using Skmr.Editor.Engine.Bitstreams.AV1;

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
        private TemporalUnit? firstUnit;
        private bool isStarted;

        protected AudioSpecificConfig? Audio { get; }

        /// <summary>Samples at the beginning of the audio that are not played</summary>
        protected int AudioDelay { get; }

        /// <summary>Samples per channel that were written so far</summary>
        protected long AudioLength { get; private set; }

        /// <summary>AV1CodecConfigurationRecord, known when the first packet is stored</summary>
        protected byte[] VideoConfiguration => firstUnit!.CreateCodecConfiguration();

        protected MediaContainerWriter(
            Stream stream, int width, int height, int fpsNumerator, int fpsDenominator,
            AudioSpecificConfig? audio, int audioDelay)
            : base(stream, width, height, fpsNumerator, fpsDenominator)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(audioDelay);
            Audio = audio;
            AudioDelay = audioDelay;
        }

        public void WriteAudio(ReadOnlySpan<byte> data)
        {
            ThrowIfDisposed();
            if (Audio is null) throw new InvalidOperationException("The file was created without an audio track");
            if (data.IsEmpty) throw new ArgumentException("The audio frame is empty", nameof(data));

            audioPackets.Enqueue(new Packet(false, AudioLength, data.ToArray(), true));
            AudioLength += Audio.FrameSize;
            StorePackets(isComplete: false);
        }

        protected override void AppendFrame(long timestamp, ReadOnlySpan<byte> data)
        {
            var unit = new TemporalUnit(data);
            if (firstUnit is null)
            {
                if (!unit.IsKeyFrame) throw new InvalidDataException("The first frame has to be an AV1 key frame");
                firstUnit = unit;
            }

            videoPackets.Enqueue(new Packet(true, timestamp, unit.Data, unit.IsKeyFrame));
            StorePackets(isComplete: false);
        }

        protected sealed override void Complete()
        {
            if (firstUnit is null) return;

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
            var audioTime = (double)(audioPackets.Peek().Time - AudioDelay) / Audio!.SampleRate;
            return videoTime <= audioTime;
        }
    }
}
