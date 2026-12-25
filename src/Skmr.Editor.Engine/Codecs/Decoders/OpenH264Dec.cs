using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.Engine.Codecs.Apis.OpenH264;

namespace Skmr.Editor.Engine.Codecs.Decoders
{
    /// <summary>
    /// Decodes H.264 with start codes (Annex B). Pictures are returned in the order in which they are displayed,
    /// with B-frames they can therefore come later than their data. Requires a 64 bit process.
    /// </summary>
    public class OpenH264Dec : IVideoDecoder, IPictureDecoder
    {
        // About the memory of the reference pictures, which the garbage collector does not see
        private const long MemoryEstimate = 32 << 20;

        private readonly IntPtr decoder;
        private bool isDisposed;

        /// <summary>Used by <see cref="TryDecode(byte[], out Frame{RGB}?)"/></summary>
        public ColorFormat ColorFormat { get; init; } = new(ColorMatrix.Bt601, IsFullRange: false);

        /// <summary>Flags of all errors that occurred, 0 if there were none (DECODING_STATE)</summary>
        public int Errors { get; private set; }

        public OpenH264Dec()
        {
            if (Functions.WelsCreateDecoder(out decoder) != 0 || decoder == IntPtr.Zero)
            {
                throw new InvalidOperationException("The OpenH264 decoder could not be created");
            }
            GC.AddMemoryPressure(MemoryEstimate);

            Functions.SetDecoderTraceLevel(decoder, 0);
            var parameters = new DecoderParameters
            {
                targetLayer = DecoderParameters.AllLayers,
                videoPropertySize = 8,
                bitstreamType = DecoderParameters.Avc,
            };
            var status = Functions.InitializeDecoder(decoder, parameters);
            if (status != 0)
            {
                Dispose();
                throw new InvalidOperationException($"OpenH264 failed with status {status} while initializing the decoder");
            }
        }

        /// <summary>The size is part of the video, the parameters are not needed.</summary>
        public OpenH264Dec(int width, int height) : this()
        {
        }

        ~OpenH264Dec() => Release();

        public bool TryDecode(byte[] frame, out Frame<RGB>? result)
        {
            var hasPicture = TryDecode(frame, 0, out var picture);
            result = hasPicture ? picture.ToFrame(ColorFormat) : null;
            return hasPicture;
        }

        /// <param name="data">All units of one frame</param>
        /// <param name="timestamp">Any number, returned with the picture that belongs to the data</param>
        public bool TryDecode(ReadOnlySpan<byte> data, long timestamp, out DecodedPicture picture)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            var info = new DecodedInfo { inputTimestamp = (ulong)timestamp };
            Errors |= Functions.DecodeFrame(decoder, data, ref info);
            return TryGetPicture(info, out picture);
        }

        /// <summary>
        /// Returns the remaining pictures one after another when there is no more data.
        /// </summary>
        public bool TryFlush(out DecodedPicture picture)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            var info = new DecodedInfo();
            Errors |= Functions.FlushFrame(decoder, ref info);
            return TryGetPicture(info, out picture);
        }

        private static bool TryGetPicture(in DecodedInfo info, out DecodedPicture picture)
        {
            picture = default;
            if (info.status != 1 || info.planeY == IntPtr.Zero) return false;

            picture = new DecodedPicture
            {
                StoredWidth = info.width,
                StoredHeight = info.height,
                Timestamp = (long)info.outputTimestamp,
                PlaneY = info.planeY,
                PlaneU = info.planeU,
                PlaneV = info.planeV,
                StrideY = info.strideY,
                StrideUV = info.strideUV,
            };
            return true;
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
            Functions.UninitializeDecoder(decoder);
            Functions.WelsDestroyDecoder(decoder);
            GC.RemoveMemoryPressure(MemoryEstimate);
        }
    }
}
