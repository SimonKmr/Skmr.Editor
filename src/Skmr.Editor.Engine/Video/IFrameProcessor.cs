using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;

namespace Skmr.Editor.Engine.Video
{
    /// <summary>
    /// Receives the pictures of a video from a <see cref="VideoScanner"/>, for example to analyze them.
    /// </summary>
    public interface IFrameProcessor
    {
        /// <param name="time">From the beginning of the video</param>
        void Process(Frame<RGB> image, TimeSpan time);
    }
}
