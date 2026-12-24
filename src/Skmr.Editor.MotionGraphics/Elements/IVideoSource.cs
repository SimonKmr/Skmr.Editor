using SkiaSharp;

namespace Skmr.Editor.MotionGraphics.Elements
{
    /// <summary>
    /// Supplies the pictures of a <see cref="Video"/>. Implement it to use another library for reading videos.
    /// </summary>
    public interface IVideoSource : IDisposable
    {
        /// <param name="time">From the beginning of the video</param>
        /// <returns>
        /// The picture that is visible at this time, null before the beginning and after the end.
        /// Belongs to the source and is only valid until the next call.
        /// </returns>
        SKImage? GetImage(TimeSpan time);
    }
}
