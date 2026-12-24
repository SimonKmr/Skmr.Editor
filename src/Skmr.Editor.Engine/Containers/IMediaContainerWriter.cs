namespace Skmr.Editor.Engine.Containers
{
    /// <summary>
    /// Container with a video and an optional audio track.
    /// </summary>
    public interface IMediaContainerWriter : IVideoContainerWriter
    {
        /// <summary>
        /// Writes the next audio frame. Every frame directly follows the previous one.
        /// </summary>
        /// <param name="data">One encoded frame, as returned by the encoder</param>
        void WriteAudio(ReadOnlySpan<byte> data);
    }
}
