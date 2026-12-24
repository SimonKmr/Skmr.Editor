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

        public int Width { get; init; }
        public int Height { get; init; }

        /// <summary>The value that was passed to the decoder together with this picture</summary>
        public long Timestamp { get; init; }

        internal IntPtr PlaneY { get; init; }
        internal IntPtr PlaneU { get; init; }
        internal IntPtr PlaneV { get; init; }
        internal int StrideY { get; init; }
        internal int StrideUV { get; init; }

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
            Parallel.For(0, Height, row =>
            {
                var y = (byte*)picture.PlaneY + row * (long)picture.StrideY;
                var u = (byte*)picture.PlaneU + row / 2 * (long)picture.StrideUV;
                var v = (byte*)picture.PlaneV + row / 2 * (long)picture.StrideUV;
                var target = (byte*)destination + row * (long)rowBytes;

                for (int x = 0; x < picture.Width; x++, target += 4)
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
