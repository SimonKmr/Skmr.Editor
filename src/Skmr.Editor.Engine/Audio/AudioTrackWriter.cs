using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Containers;

namespace Skmr.Editor.Engine.Audio
{
    /// <summary>Encodes a mix and writes it to a file while the video is written.</summary>
    /// <param name="length">Samples per channel of the whole mix</param>
    public class AudioTrackWriter(AudioMixer mixer, IAudioEncoder encoder, IMediaContainerWriter writer, long length)
    {
        private long position;

        /// <summary>Writes the sound until this position, or a bit further because of the frame size of the encoder.</summary>
        public void WriteUntil(long target)
        {
            target = Math.Min(target, length);
            while (position < target)
            {
                var count = (int)Math.Min(encoder.FrameSize, length - position);
                var samples = new float[count * AudioMixer.Channels];
                mixer.Read(position, samples);
                position += count;
                Write(encoder.TryEncode(samples, out var data), data);
            }
        }

        public void Complete()
        {
            WriteUntil(length);
            encoder.Flush();

            EncoderState state;
            while ((state = encoder.TryEncode(null, out var data)) != EncoderState.Ended) Write(state, data);
        }

        private void Write(EncoderState state, byte[]? data)
        {
            if (state == EncoderState.Failure) throw new InvalidOperationException("The sound could not be encoded");
            if (data is not null) writer.WriteAudio(data);
        }
    }
}
