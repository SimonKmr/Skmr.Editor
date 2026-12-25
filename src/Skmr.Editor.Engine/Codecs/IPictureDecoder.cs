namespace Skmr.Editor.Engine.Codecs
{
    /// <summary>
    /// Decodes a video without copying the pictures.
    /// </summary>
    public interface IPictureDecoder : IDisposable
    {
        /// <summary>Not 0 if there was an error</summary>
        int Errors { get; }

        /// <param name="data">Everything that belongs to one frame</param>
        /// <param name="timestamp">Any number, returned with the picture that belongs to the data</param>
        /// <param name="picture">Valid until the decoder is used again, usually from earlier data</param>
        bool TryDecode(ReadOnlySpan<byte> data, long timestamp, out DecodedPicture picture);

        /// <summary>Returns the remaining pictures one after another when there is no more data.</summary>
        bool TryFlush(out DecodedPicture picture);
    }
}
