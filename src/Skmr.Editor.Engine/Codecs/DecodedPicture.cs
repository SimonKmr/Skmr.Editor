using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;

namespace Skmr.Editor.Engine.Codecs
{
    /// <summary>How the colors of a video are stored</summary>
    public enum ColorMatrix { Bt601, Bt709, Bt2020 }

    /// <param name="IsFullRange">False if black is 16 and white is 235</param>
    public readonly record struct ColorFormat(ColorMatrix Matrix, bool IsFullRange);

    /// <summary>
    /// A picture in the memory of the decoder (4:2:0 with 8 bits), only valid until the decoder is used again.
    /// </summary>
    public readonly struct DecodedPicture
    {
        private const int FractionBits = 16;

        /// <summary>Of the displayed picture, after <see cref="Rotation"/></summary>
        public int Width => Rotation % 180 == 0 ? StoredWidth : StoredHeight;
        public int Height => Rotation % 180 == 0 ? StoredHeight : StoredWidth;

        /// <summary>How far the stored picture is turned clockwise when it is copied, in degrees</summary>
        internal int Rotation { get; init; }
        internal int StoredWidth { get; init; }
        internal int StoredHeight { get; init; }

        /// <summary>The value that was passed to the decoder together with this picture</summary>
        public long Timestamp { get; init; }

        internal IntPtr PlaneY { get; init; }
        internal IntPtr PlaneU { get; init; }
        internal IntPtr PlaneV { get; init; }
        internal int StrideY { get; init; }
        internal int StrideUV { get; init; }

        /// <summary>Keeps the memory alive if it does not belong to a decoder</summary>
        private byte[]? Memory { get; init; }

        /// <summary>
        /// Copies the picture, so that it stays valid when the decoder is used again.
        /// </summary>
        /// <param name="reusable">Copy that is no longer needed, its memory is used if it is large enough</param>
        internal unsafe DecodedPicture Copy(DecodedPicture reusable = default)
        {
            var (chromaWidth, chromaHeight) = ((StoredWidth + 1) / 2, (StoredHeight + 1) / 2);
            var (sizeY, sizeUV) = (StoredWidth * StoredHeight, chromaWidth * chromaHeight);

            var memory = reusable.Memory;
            if (memory is null || memory.Length < sizeY + 2 * sizeUV) memory = GC.AllocateUninitializedArray<byte>(sizeY + 2 * sizeUV, pinned: true);

            var start = (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref memory[0]);
            var copy = this with
            {
                PlaneY = start,
                PlaneU = start + sizeY,
                PlaneV = start + sizeY + sizeUV,
                StrideY = StoredWidth,
                StrideUV = chromaWidth,
                Memory = memory,
            };
            CopyPlane(PlaneY, StrideY, copy.PlaneY, StoredWidth, StoredHeight);
            CopyPlane(PlaneU, StrideUV, copy.PlaneU, chromaWidth, chromaHeight);
            CopyPlane(PlaneV, StrideUV, copy.PlaneV, chromaWidth, chromaHeight);
            return copy;
        }

        private static unsafe void CopyPlane(IntPtr source, int stride, IntPtr target, int width, int height)
        {
            for (int row = 0; row < height; row++)
            {
                Buffer.MemoryCopy((byte*)source + row * (long)stride, (byte*)target + row * (long)width, width, width);
            }
        }

        /// <summary>
        /// Writes blue, green, red and an opaque alpha for every pixel.
        /// </summary>
        /// <param name="rowBytes">Distance between two rows</param>
        public unsafe void CopyTo(IntPtr destination, int rowBytes, ColorFormat format)
        {
            var (kr, kb) = format.Matrix switch
            {
                ColorMatrix.Bt709 => (0.2126, 0.0722),
                ColorMatrix.Bt2020 => (0.2627, 0.0593),
                _ => (0.299, 0.114),
            };
            var kg = 1 - kr - kb;

            const double one = 1 << FractionBits;
            var scaleY = one * (format.IsFullRange ? 1 : 255.0 / 219);
            var scaleC = one * (format.IsFullRange ? 1 : 255.0 / 224);

            var y1 = (int)Math.Round(scaleY);
            var rv = (int)Math.Round(scaleC * 2 * (1 - kr));
            var bu = (int)Math.Round(scaleC * 2 * (1 - kb));
            var gu = (int)Math.Round(scaleC * 2 * (1 - kb) * kb / kg);
            var gv = (int)Math.Round(scaleC * 2 * (1 - kr) * kr / kg);
            var offset = (1 << (FractionBits - 1)) - (format.IsFullRange ? 0 : 16 * y1);

            var picture = this;

            // Where the first stored pixel is in the displayed picture, and the way from there to the next stored pixel and row
            var (right, bottom) = (StoredWidth - 1L, StoredHeight - 1L);
            var (origin, nextPixel, nextRow) = Rotation switch
            {
                90 => (bottom * 4, (long)rowBytes, -4L),
                180 => (bottom * rowBytes + right * 4, -4L, -(long)rowBytes),
                270 => (right * rowBytes, -(long)rowBytes, 4L),
                _ => (0L, 4L, (long)rowBytes),
            };

            Parallel.For(0, StoredHeight, row =>
            {
                var y = (byte*)picture.PlaneY + row * (long)picture.StrideY;
                var u = (byte*)picture.PlaneU + row / 2 * (long)picture.StrideUV;
                var v = (byte*)picture.PlaneV + row / 2 * (long)picture.StrideUV;
                var target = (byte*)destination + origin + row * nextRow;

                for (int x = 0; x < picture.StoredWidth; x++, target += nextPixel)
                {
                    var luma = y[x] * y1 + offset;
                    var cb = u[x / 2] - 128;
                    var cr = v[x / 2] - 128;
                    target[0] = Clamp(luma + bu * cb);
                    target[1] = Clamp(luma - gu * cb - gv * cr);
                    target[2] = Clamp(luma + rv * cr);
                    target[3] = 255;
                }
            });
        }

        public unsafe Frame<RGB> ToFrame(ColorFormat format)
        {
            var data = new byte[Width * Height * 4];
            fixed (byte* pointer = data) CopyTo((IntPtr)pointer, Width * 4, format);

            var pixels = new RGB[Width * Height];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new RGB(data[i * 4 + 2], data[i * 4 + 1], data[i * 4]);
            return new Frame<RGB>(Width, Height, pixels);
        }

        private static byte Clamp(int value)
        {
            value >>= FractionBits;
            return (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
        }
    }
}
