using Skmr.Editor.Engine.Codecs;

namespace Skmr.Editor.Engine.Video
{
    /// <summary>What is different between the codecs</summary>
    internal abstract class VideoConfiguration
    {
        public int Width { get; protected init; }
        public int Height { get; protected init; }
        public ColorFormat ColorFormat { get; protected init; }

        public abstract IPictureDecoder CreateDecoder();

        /// <summary>Converts a frame of the container for the decoder.</summary>
        public virtual byte[] Convert(byte[] frame, bool isKeyFrame) => frame;

        /// <summary>Whether the frame is only needed for decoding and never displayed</summary>
        public virtual bool IsHidden(byte[] frame) => false;

        /// <summary>Whether the decoder can start at this frame, which is a key frame of the container</summary>
        public abstract bool IsEntryPoint(byte[] frame);
    }
}
