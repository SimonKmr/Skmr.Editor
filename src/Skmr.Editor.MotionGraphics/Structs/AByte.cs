using Skmr.Editor.Data.Colors;
using Skmr.Editor.Data.Interfaces;
using System.Numerics;

namespace Skmr.Editor.MotionGraphics.Structs
{
    public struct AByte :
            ISubtractionOperators<AByte, AByte, Difference<AByte>>,
            IMultiplyOperators<Difference<AByte>, float, Difference<AByte>>,
            IAdditionOperators<AByte, Difference<AByte>, AByte>,
        IDefault<AByte>
    {
        public byte value;

        public AByte(byte value)
        {
            this.value = value;
        }

        public static Difference<AByte> operator -(AByte left, AByte right)
        {
            return new Difference<AByte>(new float[]
            {
                left.value - right.value
            });
        }

        static Difference<AByte> IMultiplyOperators<Difference<AByte>, float, Difference<AByte>>.operator *(Difference<AByte> left, float right)
        {
            return new Difference<AByte>(new float[]
            {
                left.Values[0] * right
            });
        }

        public static AByte operator +(AByte left, Difference<AByte> right)
        {
            // A transition can go beyond both values
            return new AByte((byte)Math.Clamp(left.value + right.Values[0], 0, 255));
        }

        public static AByte GetDefault()
        {
            return new AByte(0);
        }
    }
}
