namespace Skmr.Editor.Engine.Codecs
{
    public interface IAudioEncoder : IDisposable
    {
        int SampleRate { get; }
        int Channels { get; }

        /// <summary>Samples per channel in each frame</summary>
        int FrameSize { get; }

        /// <param name="samples">
        /// One frame of interleaved samples between -1 and 1. Only the last frame can be shorter.
        /// Null after <see cref="Flush"/> to receive the remaining data.
        /// </param>
        /// <param name="result">Null if the encoder needs more samples first</param>
        EncoderState TryEncode(float[]? samples, out byte[]? result);

        void Flush();
    }
}
