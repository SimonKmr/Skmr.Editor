using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Codecs.Decoders;
using Skmr.Editor.Engine.Containers;

namespace Skmr.Editor.Engine.Video
{
    /// <summary>For H.264, H.265, VP8 and VP9. The format is taken from the first picture, because it is not always in the container.</summary>
    internal class CodexConfiguration : VideoConfiguration
    {
        // H.264: the types of all units with pictures, decoding can start at the last one
        private const int FirstPicture = 1, InstantRefresh = 5;

        // H.265: the types of all units with pictures at which decoding can start
        private const int FirstRandomAccess = 16, LastRandomAccess = 21, FirstWithoutPicture = 32;

        private readonly CodexCodec codec;
        private readonly byte[] data;
        private readonly VideoColor color;
        private readonly int lengthSize;

        /// <param name="data">The content of avcC or hvcC for H.264 and H.265</param>
        /// <param name="samples">
        /// Parts of the video in the order in which they are decoded. The first one with a picture is used, others can be damaged.
        /// </param>
        public CodexConfiguration(CodexCodec codec, byte[] data, VideoColor color, IEnumerable<IEnumerable<byte[]>> samples)
        {
            var (headerSize, lengthPosition) = codec switch
            {
                CodexCodec.H264 => (7, 4),
                CodexCodec.Hevc => (23, 21),
                _ => (0, 0),
            };
            if (data.Length < headerSize) throw new InvalidDataException("The configuration of the video is invalid");

            this.codec = codec;
            this.color = color;
            this.data = headerSize > 0 ? data : [];
            lengthSize = headerSize > 0 ? (data[lengthPosition] & 0b11) + 1 : 0;

            var isUnsupported = false;
            foreach (var frames in samples)
            {
                using var decoder = new CodexDec(codec, this.data, color);
                if (TryDecodeFirst(decoder, frames, out var picture))
                {
                    Width = picture.Width;
                    Height = picture.Height;
                    ColorFormat = decoder.ColorFormat;
                    return;
                }
                isUnsupported |= decoder.IsUnsupported;
            }
            if (isUnsupported) throw new NotSupportedException("The video uses features of its codec that are not supported");
            throw new InvalidDataException("The video could not be decoded");
        }

        private static bool TryDecodeFirst(CodexDec decoder, IEnumerable<byte[]> frames, out DecodedPicture picture)
        {
            foreach (var frame in frames)
            {
                if (decoder.TryDecode(frame, 0, out picture)) return true;
            }
            return decoder.TryFlush(out picture);
        }

        public override IPictureDecoder CreateDecoder() => new CodexDec(codec, data, color);

        public override bool IsHidden(byte[] frame)
        {
            if (frame.Length == 0) return false;
            switch (codec)
            {
                case CodexCodec.Vp8:
                    return (frame[0] & 0b10000) == 0;
                case CodexCodec.Vp9:
                    // Profile 3 has another bit in front of these: an old picture is shown, no key frame, visible
                    var bits = (frame[0] & 0b110000) == 0b110000 ? frame[0] : frame[0] >> 1;
                    return (bits & 0b101) == 0;
                default:
                    return false;
            }
        }

        public override bool IsEntryPoint(byte[] frame)
        {
            if (lengthSize == 0) return true;

            for (long position = 0; position + lengthSize < frame.Length;)
            {
                long length = 0;
                for (int i = 0; i < lengthSize; i++) length = length << 8 | frame[position++];

                if (codec == CodexCodec.H264)
                {
                    var type = frame[position] & 0b11111;
                    if (type is >= FirstPicture and <= InstantRefresh) return type == InstantRefresh;
                }
                else
                {
                    var type = frame[position] >> 1 & 0b111111;
                    if (type < FirstWithoutPicture) return type is >= FirstRandomAccess and <= LastRandomAccess;
                }
                position += length;
            }
            return false;
        }
    }
}
