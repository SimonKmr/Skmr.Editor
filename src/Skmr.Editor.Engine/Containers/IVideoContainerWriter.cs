namespace Skmr.Editor.Engine.Containers
{
    public interface IVideoContainerWriter : IDisposable
    {
        /// <param name="timestamp">Frame number. The first written frame becomes the start of the video.
        /// Frames are written in the order in which the encoder returns them.</param>
        /// <param name="data">One encoded frame, as returned by the encoder</param>
        void WriteFrame(long timestamp, ReadOnlySpan<byte> data);
    }
}
