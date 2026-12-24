using Skmr.Editor.Data.Interfaces;

namespace Skmr.Editor.Data.Colors
{
    public struct RGB(byte r, byte g, byte b) : IColorModel, IDefault<RGB>
    {
        public byte r = r;
        public byte g = g;
        public byte b = b;

        public static int SizeInBytes => 3;

        public static RGB GetDefault()
        {
            return new RGB(0, 0, 0);
        }

        public void WriteTo(Span<byte> destination, int start)
        {
            destination[start + 0] = r;
            destination[start + 1] = g;
            destination[start + 2] = b;
        }
    }
}
