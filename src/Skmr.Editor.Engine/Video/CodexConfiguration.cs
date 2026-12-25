using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Codecs.Decoders;

namespace Skmr.Editor.Engine.Video
{
    /// <summary>For H.265, VP8 and VP9. The format is taken from the first picture, because it is not always in the container.</summary>
    internal class CodexConfiguration : VideoConfiguration
    {
        // In H.265 these are the types of all units with pictures at which decoding can start
        private const int FirstRandomAccess = 16, LastRandomAccess = 21, FirstWithoutPicture = 32;

        private readonly CodexCodec codec;
        private readonly byte[] data;
        private readonly int lengthSize;

        /// <param name="data">The content of hvcC for H.265</param>
        /// <param name="frames">The first frames of the video, in the order in which they are decoded</param>
        public CodexConfiguration(CodexCodec codec, byte[] data, IEnumerable<byte[]> frames)
        {
            const int headerSize = 23;
            if (codec == CodexCodec.Hevc && data.Length < headerSize) throw new InvalidDataException("The H.265 configuration of the video is invalid");

            this.codec = codec;
            this.data = codec == CodexCodec.Hevc ? data : [];
            lengthSize = codec == CodexCodec.Hevc ? (data[21] & 0b11) + 1 : 0;

            using var decoder = new CodexDec(codec, this.data);
            if (!TryDecodeFirst(decoder, frames, out var picture))
            {
                if (decoder.IsUnsupported) throw new NotSupportedException("The video uses features of its codec that are not supported");
                throw new InvalidDataException("The video could not be decoded");
            }
            Width = picture.Width;
            Height = picture.Height;
            ColorFormat = decoder.ColorFormat;
        }

        private static bool TryDecodeFirst(CodexDec decoder, IEnumerable<byte[]> frames, out DecodedPicture picture)
        {
            foreach (var frame in frames)
            {
                if (decoder.TryDecode(frame, 0, out picture) || decoder.TryFlush(out picture)) return true;
            }
            picture = default;
            return false;
        }

        public override IPictureDecoder CreateDecoder() => new CodexDec(codec, data);

        public override bool IsEntryPoint(byte[] frame)
        {
            if (codec != CodexCodec.Hevc) return true;

            for (long position = 0; position + lengthSize < frame.Length;)
            {
                long length = 0;
                for (int i = 0; i < lengthSize; i++) length = length << 8 | frame[position++];

                var type = frame[position] >> 1 & 0b111111;
                if (type < FirstWithoutPicture) return type is >= FirstRandomAccess and <= LastRandomAccess;
                position += length;
            }
            return false;
        }
    }
}
