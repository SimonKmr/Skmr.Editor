using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.Engine.Codecs.Apis.Codex;
using Skmr.Editor.Engine.Codecs.Decoders;

namespace Skmr.Editor.Engine.Codecs.Encoders
{
    /// <summary>
    /// Encodes VP8 with the library Codex of this repository, fast enough to record a webcam. Every picture is returned immediately.
    /// </summary>
    public class Vp8Enc : IVideoEncoder
    {
        private const double DefaultBitsPerPixel = 0.1;
        private const int KeyFrameSeconds = 2;
        private const int MaximumSize = (1 << 14) - 1;

        private readonly IntPtr encoder;
        private readonly byte[] planes;
        private long frameNumber;
        private bool isDisposed;

        public int Width { get; }
        public int Height { get; }

        /// <summary>Target in bits per second</summary>
        public int Bitrate { get; }

        public bool IsFlushed { get; private set; }

        /// <param name="bitrate">Target in bits per second, null to choose it by resolution and frame rate</param>
        public Vp8Enc(int width, int height, float fps = 30, int? bitrate = null)
        {
            // The colors of 2x2 pixels are stored together
            if (width is < 2 or > MaximumSize || width % 2 != 0) throw new ArgumentOutOfRangeException(nameof(width), width, "Has to be even and less than 16384");
            if (height is < 2 or > MaximumSize || height % 2 != 0) throw new ArgumentOutOfRangeException(nameof(height), height, "Has to be even and less than 16384");
            if (!(fps > 0 && float.IsFinite(fps))) throw new ArgumentOutOfRangeException(nameof(fps));
            if (bitrate <= 0) throw new ArgumentOutOfRangeException(nameof(bitrate));

            Width = width;
            Height = height;
            Bitrate = bitrate ?? (int)Math.Min(int.MaxValue, width * (double)height * fps * DefaultBitsPerPixel);
            planes = new byte[width * height * 3 / 2];

            var keyFrameInterval = (uint)Math.Max(1, Math.Round(fps * KeyFrameSeconds));
            encoder = EncoderFunctions.Create(CodexCodec.Vp8, (uint)width, (uint)height, fps, (uint)Bitrate, keyFrameInterval, (uint)Environment.ProcessorCount);
            if (encoder == IntPtr.Zero)
            {
                GC.SuppressFinalize(this);
                throw new InvalidOperationException("The VP8 encoder could not be created");
            }
        }

        ~Vp8Enc() => Release();

        public unsafe EncoderState TryEncode(Frame<RGB>? image, out byte[]? result)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            result = null;

            // Nothing remains after the last frame
            if (image is null) return IsFlushed ? EncoderState.Ended : EncoderState.Unknown;
            if (IsFlushed) throw new InvalidOperationException("The encoder is already flushed");
            if (image.Width != Width || image.Height != Height)
            {
                throw new ArgumentException($"Expected a frame with {Width}x{Height} pixels", nameof(image));
            }

            Parallel.For(0, Height / 2, row => ConvertRows(image, row));
            fixed (byte* pointer = planes)
            {
                if (EncoderFunctions.Encode(encoder, pointer, frameNumber++) != CodexStatus.Success) return EncoderState.Failure;
            }
            if (EncoderFunctions.Next(encoder, out var packet) == 0) return EncoderState.Failure;

            result = new ReadOnlySpan<byte>((void*)packet.data, (int)packet.length).ToArray();
            return EncoderState.Success;
        }

        // VP8 always means BT.601 with the values 16 to 235, the factors are multiplied by 65536
        private void ConvertRows(Frame<RGB> image, int row)
        {
            const int half = 1 << 15;
            var pixels = image.GetSpan();
            var luma = planes.AsSpan(row * 2 * Width, Width * 2);
            var u = planes.AsSpan(Width * Height + row * (Width / 2), Width / 2);
            var v = planes.AsSpan(Width * Height * 5 / 4 + row * (Width / 2), Width / 2);
            for (int x = 0; x < Width; x += 2)
            {
                int r = 0, g = 0, b = 0;
                for (int i = 0; i < 4; i++)
                {
                    var (column, line) = (x + (i & 1), i >> 1);
                    var pixel = pixels[(row * 2 + line) * Width + column];
                    luma[line * Width + column] = (byte)((16829 * pixel.r + 33039 * pixel.g + 6416 * pixel.b + (16 << 16) + half) >> 16);
                    r += pixel.r;
                    g += pixel.g;
                    b += pixel.b;
                }
                u[x / 2] = (byte)((-9714 * r - 19071 * g + 28785 * b + (128 << 18) + half * 4) >> 18);
                v[x / 2] = (byte)((28785 * r - 24103 * g - 4682 * b + (128 << 18) + half * 4) >> 18);
            }
        }

        public void Flush() => IsFlushed = true;

        public void Dispose()
        {
            Release();
            GC.SuppressFinalize(this);
        }

        private void Release()
        {
            if (isDisposed || encoder == IntPtr.Zero) return;
            isDisposed = true;
            EncoderFunctions.Destroy(encoder);
        }
    }
}
