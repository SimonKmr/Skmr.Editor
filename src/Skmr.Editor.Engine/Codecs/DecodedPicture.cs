using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;

namespace Skmr.Editor.Engine.Codecs
{
    /// <summary>How the colors of a video are stored</summary>
    public enum ColorMatrix { Bt601, Bt709, Bt2020 }

    /// <summary>How brightness is stored. PQ and HLG are used for HDR, they are converted to SDR.</summary>
    public enum ColorTransfer { Sdr, Pq, Hlg }

    /// <param name="IsFullRange">False if black is 16 and white is 235</param>
    public readonly record struct ColorFormat(ColorMatrix Matrix, bool IsFullRange, ColorTransfer Transfer = ColorTransfer.Sdr)
    {
        /// <summary>How much the colors contribute to the brightness</summary>
        internal (double Red, double Green, double Blue) GetWeights()
        {
            var (kr, kb) = Matrix switch
            {
                ColorMatrix.Bt709 => (0.2126, 0.0722),
                ColorMatrix.Bt2020 => (0.2627, 0.0593),
                _ => (0.299, 0.114),
            };
            return (kr, 1 - kr - kb, kb);
        }

        /// <param name="coefficients">Number of ITU-T H.273, H.264 uses the same</param>
        internal static ColorMatrix GetMatrix(int? coefficients, int height) => coefficients switch
        {
            1 => ColorMatrix.Bt709,
            4 or 5 or 6 => ColorMatrix.Bt601,
            9 or 10 => ColorMatrix.Bt2020,
            // Not specified, players assume the same
            _ => height >= 720 ? ColorMatrix.Bt709 : ColorMatrix.Bt601,
        };
    }

    /// <summary>
    /// A picture in the memory of the decoder (Y, U and V), only valid until the decoder is used again.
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

        internal int BitDepth { get; init; } = 8;

        /// <summary>Bytes of one value, 2 if the values have 16 bits or are stored in this way</summary>
        internal int SampleSize { get; init; } = sizeof(byte);

        /// <summary>By how many bits the size of U and V is shifted</summary>
        internal int ChromaShiftX { get; init; } = 1;
        internal int ChromaShiftY { get; init; } = 1;

        internal IntPtr PlaneY { get; init; }
        internal IntPtr PlaneU { get; init; }
        internal IntPtr PlaneV { get; init; }
        /// <summary>In bytes, as the other one</summary>
        internal int StrideY { get; init; }
        internal int StrideUV { get; init; }

        /// <summary>Keeps the memory alive if it does not belong to a decoder</summary>
        private byte[]? Memory { get; init; }

        public DecodedPicture()
        {
        }

        /// <summary>
        /// Copies the picture, so that it stays valid when the decoder is used again.
        /// </summary>
        /// <param name="reusable">Copy that is no longer needed, its memory is used if it is large enough</param>
        internal unsafe DecodedPicture Copy(DecodedPicture reusable = default)
        {
            var (rowY, rowUV) = (StoredWidth * SampleSize, GetChromaSize(StoredWidth, ChromaShiftX) * SampleSize);
            var chromaHeight = GetChromaSize(StoredHeight, ChromaShiftY);
            var (sizeY, sizeUV) = (rowY * StoredHeight, rowUV * chromaHeight);

            var memory = reusable.Memory;
            if (memory is null || memory.Length < sizeY + 2 * sizeUV) memory = GC.AllocateUninitializedArray<byte>(sizeY + 2 * sizeUV, pinned: true);

            var start = (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref memory[0]);
            var copy = this with
            {
                PlaneY = start,
                PlaneU = start + sizeY,
                PlaneV = start + sizeY + sizeUV,
                StrideY = rowY,
                StrideUV = rowUV,
                Memory = memory,
            };
            CopyPlane(PlaneY, StrideY, copy.PlaneY, rowY, StoredHeight);
            CopyPlane(PlaneU, StrideUV, copy.PlaneU, rowUV, chromaHeight);
            CopyPlane(PlaneV, StrideUV, copy.PlaneV, rowUV, chromaHeight);
            return copy;
        }

        private static int GetChromaSize(int size, int shift) => (size + (1 << shift) - 1) >> shift;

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
            if (SampleSize == sizeof(byte)) CopyTo<byte>(destination, rowBytes, format);
            else CopyTo<ushort>(destination, rowBytes, format);
        }

        private unsafe void CopyTo<T>(IntPtr destination, int rowBytes, ColorFormat format) where T : unmanaged
        {
            var (kr, kg, kb) = format.GetWeights();

            // More bits only make the steps smaller, except that the largest value is always white in full range
            var shift = FractionBits + BitDepth - 8;
            const double one = 1 << FractionBits;
            var full = 255.0 * (1 << (BitDepth - 8)) / ((1 << BitDepth) - 1);
            var scaleY = one * (format.IsFullRange ? full : 255.0 / 219);
            var scaleC = one * (format.IsFullRange ? full : 255.0 / 224);

            var y1 = (int)Math.Round(scaleY);
            var rv = (int)Math.Round(scaleC * 2 * (1 - kr));
            var bu = (int)Math.Round(scaleC * 2 * (1 - kb));
            var gu = (int)Math.Round(scaleC * 2 * (1 - kb) * kb / kg);
            var gv = (int)Math.Round(scaleC * 2 * (1 - kr) * kr / kg);
            var neutral = 1 << (BitDepth - 1);
            var offset = (1 << (shift - 1)) - (format.IsFullRange ? 0 : (16 << (BitDepth - 8)) * y1);
            var hdr = SampleSize == sizeof(ushort) && format.Transfer != ColorTransfer.Sdr ? HdrConversion.Get(format) : null;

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
                var chromaRow = (row >> picture.ChromaShiftY) * (long)picture.StrideUV;
                var y = (T*)((byte*)picture.PlaneY + row * (long)picture.StrideY);
                var u = (T*)((byte*)picture.PlaneU + chromaRow);
                var v = (T*)((byte*)picture.PlaneV + chromaRow);
                var chromaShift = picture.ChromaShiftX;
                var target = (byte*)destination + origin + row * nextRow;

                if (hdr is not null)
                {
                    hdr.ConvertRow((ushort*)y, (ushort*)u, (ushort*)v, chromaShift, picture.BitDepth, format, picture.StoredWidth, target, nextPixel);
                    return;
                }

                for (int x = 0; x < picture.StoredWidth; x++, target += nextPixel)
                {
                    var luma = GetValue(y[x]) * y1 + offset;
                    var cb = GetValue(u[x >> chromaShift]) - neutral;
                    var cr = GetValue(v[x >> chromaShift]) - neutral;
                    target[0] = Clamp(luma + bu * cb, shift);
                    target[1] = Clamp(luma - gu * cb - gv * cr, shift);
                    target[2] = Clamp(luma + rv * cr, shift);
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

        private static int GetValue<T>(T sample) where T : unmanaged
        {
            return typeof(T) == typeof(byte) ? (byte)(object)sample : (ushort)(object)sample;
        }

        private static byte Clamp(int value, int shift)
        {
            value >>= shift;
            return (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
        }
    }
}
