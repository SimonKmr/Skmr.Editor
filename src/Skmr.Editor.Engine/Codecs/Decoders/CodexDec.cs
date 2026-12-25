using Skmr.Editor.Engine.Codecs.Apis.Codex;
using Skmr.Editor.Engine.Containers;

namespace Skmr.Editor.Engine.Codecs.Decoders
{
    public enum CodexCodec { Hevc = 1, Vp8, Vp9, H264 }

    /// <summary>
    /// Decodes H.264, H.265, VP8 and VP9 with the library Codex of this repository. Pictures are returned in the order
    /// in which they are displayed.
    /// </summary>
    public class CodexDec : IPictureDecoder
    {
        private const int MaximumThreads = 8;

        // About the memory of the reference pictures, which the garbage collector does not see
        private const long MemoryEstimate = 64 << 20;

        private const int RgbMatrix = 0;

        private readonly IntPtr decoder;
        private readonly VideoColor color;
        private bool isDisposed;
        private bool isFlushed;

        public int Errors { get; private set; }

        /// <summary>The error was caused by a feature that the decoder does not have</summary>
        public bool IsUnsupported { get; private set; }

        /// <summary>Of the last picture</summary>
        public ColorFormat ColorFormat { get; private set; }

        /// <param name="configuration">The content of avcC or hvcC for H.264 and H.265, not used for the others</param>
        /// <param name="color">Used if the video itself does not contain it</param>
        public unsafe CodexDec(CodexCodec codec, ReadOnlySpan<byte> configuration, VideoColor color)
        {
            this.color = color;
            fixed (byte* pointer = configuration)
            {
                decoder = Functions.Create(codec, pointer, (nuint)configuration.Length, (uint)Math.Min(Environment.ProcessorCount, MaximumThreads));
            }
            if (decoder == IntPtr.Zero)
            {
                GC.SuppressFinalize(this);
                throw new InvalidDataException("The configuration of the video is invalid or not supported");
            }
            GC.AddMemoryPressure(MemoryEstimate);
        }

        ~CodexDec() => Release();

        public unsafe bool TryDecode(ReadOnlySpan<byte> data, long timestamp, out DecodedPicture picture)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            isFlushed = false;
            fixed (byte* pointer = data) Check(Functions.Decode(decoder, pointer, (nuint)data.Length, timestamp));
            return TryGetPicture(out picture);
        }

        public bool TryFlush(out DecodedPicture picture)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);

            // One call makes all remaining pictures available
            if (!isFlushed) Check(Functions.Flush(decoder));
            isFlushed = true;
            return TryGetPicture(out picture);
        }

        private void Check(CodexStatus status)
        {
            if (status == CodexStatus.Success) return;
            Errors |= (int)status;
            IsUnsupported |= status == CodexStatus.Unsupported;
        }

        private bool TryGetPicture(out DecodedPicture picture)
        {
            picture = default;
            if (Functions.Next(decoder, out var source) == 0) return false;

            if (source.matrix == RgbMatrix)
            {
                Check(CodexStatus.Unsupported);
                return false;
            }

            ColorFormat = GetColorFormat(source);
            picture = new DecodedPicture
            {
                StoredWidth = source.width,
                StoredHeight = source.height,
                BitDepth = source.bitDepth,
                SampleSize = sizeof(ushort),
                ChromaShiftX = source.chromaShiftX,
                ChromaShiftY = source.chromaShiftY,
                Timestamp = source.timestamp,
                PlaneY = source.planeY,
                PlaneU = source.planeU,
                PlaneV = source.planeV,
                StrideY = source.strideY * sizeof(ushort),
                StrideUV = source.strideU * sizeof(ushort),
            };
            return true;
        }

        private ColorFormat GetColorFormat(in Picture picture)
        {
            var matrix = picture.matrix == VideoColor.Unknown ? color.Matrix : picture.matrix;
            var transfer = (picture.transfer == VideoColor.Unknown ? color.Transfer : picture.transfer) switch
            {
                16 => ColorTransfer.Pq,
                18 => ColorTransfer.Hlg,
                _ => ColorTransfer.Sdr,
            };
            return new ColorFormat(ColorFormat.GetMatrix(matrix, picture.height), picture.isFullRange != 0, transfer);
        }

        public void Dispose()
        {
            Release();
            GC.SuppressFinalize(this);
        }

        private void Release()
        {
            if (isDisposed || decoder == IntPtr.Zero) return;
            isDisposed = true;
            Functions.Destroy(decoder);
            GC.RemoveMemoryPressure(MemoryEstimate);
        }
    }
}
