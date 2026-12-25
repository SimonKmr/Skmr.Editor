namespace Skmr.Editor.Engine.Containers.Formats
{
    /// <param name="Data">The frame in the form in which containers store it</param>
    /// <param name="IsKeyFrame">True if decoding can start here</param>
    public readonly record struct VideoSample(byte[] Data, bool IsKeyFrame);

    /// <summary>
    /// An instance belongs to one file, because it can collect the configuration from the first frame.
    /// </summary>
    public interface IVideoFormat : ITrackFormat
    {
        /// <summary>Additional MP4 brand of the codec, null if there is none</summary>
        string? Mp4Brand { get; }

        /// <summary>
        /// True if frames can be stored in a different order than they are displayed (B-frames).
        /// </summary>
        bool CanReorderFrames { get; }

        /// <summary>For Matroska, only needed if the codec does not store it itself</summary>
        VideoColor Color => new();

        /// <summary>
        /// Converts the output of the encoder. The configuration has to be available after the first key frame.
        /// </summary>
        VideoSample Read(ReadOnlySpan<byte> frame);
    }
}
