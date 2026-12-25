using Skmr.Editor.Data.Interfaces;
using System.Numerics;

namespace Skmr.Editor.Data.Colors
{
    public struct RGBA :
        ISubtractionOperators<RGBA, RGBA, Difference<RGBA>>,
        IMultiplyOperators<Difference<RGBA>, float, Difference<RGBA>>,
        IAdditionOperators<RGBA, Difference<RGBA>, RGBA>,
        IColorModel,
        IDefault<RGBA>
    {
        public RGBA(byte r, byte g, byte b, byte a)
        {
            this.r = r;
            this.g = g;
            this.b = b;
            this.a = a;
        }

        public byte r;
        public byte g;
        public byte b;
        public byte a;

        public static Difference<RGBA> operator -(RGBA left, RGBA right)
        {
            var res = new Difference<RGBA>(
                new float[]
                {
                    left.r - right.r,
                    left.g - right.g,
                    left.b - right.b,
                    left.a - right.a
                });
            return res;
        }

        static Difference<RGBA> IMultiplyOperators<Difference<RGBA>, float, Difference<RGBA>>.operator *(Difference<RGBA> left, float right)
        {
            var res = new Difference<RGBA>(new float[]
            {
                left.Values[0] * right,
                left.Values[1] * right,
                left.Values[2] * right,
                left.Values[3] * right,
            });
            return res;
        }

        public static RGBA operator +(RGBA left, Difference<RGBA> right)
        {
            var res = new RGBA(
                Add(left.r, right.Values[0]),
                Add(left.g, right.Values[1]),
                Add(left.b, right.Values[2]),
                Add(left.a, right.Values[3]));
            return res;
        }

        // A transition can go beyond both values
        private static byte Add(byte value, float difference) => (byte)Math.Clamp(value + difference, 0, 255);

        public static RGBA GetDefault()
        {
            return new RGBA(0, 0, 0, 255);
        }

        public static int SizeInBytes => 4;

        public void WriteTo(Span<byte> destination, int start)
        {
            destination[start + 0] = r;
            destination[start + 1] = g;
            destination[start + 2] = b;
            destination[start + 3] = a;
        }
    }
}
