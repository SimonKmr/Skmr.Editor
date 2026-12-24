namespace Skmr.Editor.Engine.Codecs
{
    public interface IAudioDecoder : IDisposable
    {
        int SampleRate { get; }
        int Channels { get; }

        /// <param name="samples">Interleaved samples between -1 and 1</param>
        /// <returns>False if the frame does not contain any audio</returns>
        bool TryDecode(byte[] frame, out float[]? samples);
    }
}
