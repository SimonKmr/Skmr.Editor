using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.Data.Interfaces;
using Skmr.Editor.MotionGraphics;
using Skmr.Editor.MotionGraphics.Attributes;
using Skmr.Editor.MotionGraphics.Structs;
using System;
using System.Linq;
using System.Numerics;

namespace Skmr.Editor.App.Models
{
    /// <summary>
    /// Translates between the numbers that are edited and the attributes of the library.
    /// </summary>
    public abstract class ValueKind
    {
        public static ValueKind Vector { get; } = new ValueKind<Vec2D>(["X", "Y"], float.MinValue, float.MaxValue, false,
            v => new Vec2D((float)v[0], (float)v[1]), v => [v.x, v.y]);
        public static ValueKind Color { get; } = new ValueKind<RGBA>(["R", "G", "B", "A"], 0, 255, true,
            v => new RGBA((byte)v[0], (byte)v[1], (byte)v[2], (byte)v[3]), v => [v.r, v.g, v.b, v.a]);
        public static ValueKind Byte { get; } = new ValueKind<AByte>([""], 0, 255, true,
            v => new AByte((byte)v[0]), v => [v.value]);
        public static ValueKind Integer { get; } = new ValueKind<AInt>([""], -1_000_000, 1_000_000, true,
            v => new AInt((int)v[0]), v => [v.value]);
        public static ValueKind Float { get; } = new ValueKind<AFloat>([""], float.MinValue, float.MaxValue, false,
            v => new AFloat((float)v[0]), v => [v.value]);

        private static readonly ValueKind[] all = [Vector, Color, Byte, Integer, Float];

        public string[] Components { get; }
        public double Minimum { get; }
        public double Maximum { get; }
        public bool IsInteger { get; }

        /// <summary>IAttribute of the value type</summary>
        public abstract Type AttributeType { get; }

        protected ValueKind(string[] components, double minimum, double maximum, bool isInteger)
        {
            Components = components;
            Minimum = minimum;
            Maximum = maximum;
            IsInteger = isInteger;
        }

        /// <returns>null when values of this type can not be edited</returns>
        public static ValueKind? FromAttributeType(Type type) => all.FirstOrDefault(x => x.AttributeType == type);

        public double Coerce(double value)
        {
            if (!double.IsFinite(value)) return Math.Clamp(0, Minimum, Maximum);
            return Math.Clamp(IsInteger ? Math.Round(value) : value, Minimum, Maximum);
        }

        public abstract object CreateAttribute(AnimatedProperty property);
        public abstract double[] GetValue(object attribute, int frame);
    }

    public class ValueKind<T>(string[] components, double minimum, double maximum, bool isInteger,
        Func<double[], T> create, Func<T, double[]> split) : ValueKind(components, minimum, maximum, isInteger)
        where T :
            ISubtractionOperators<T, T, Difference<T>>,
            IMultiplyOperators<Difference<T>, float, Difference<T>>,
            IAdditionOperators<T, Difference<T>, T>,
            IDefault<T>
    {
        public override Type AttributeType => typeof(IAttribute<T>);

        public override object CreateAttribute(AnimatedProperty property)
        {
            if (!property.IsAnimated) return new StaticAttribute<T>(create(property.Value));

            var attribute = new InterpolatedAttribute<T>();
            foreach (var keyframe in property.Keyframes)
            {
                attribute.Add(new Keyframe<T>
                {
                    Frame = keyframe.Frame,
                    Value = create(keyframe.Value),
                    Transition = keyframe.Easing.ToTransition(),
                });
            }
            return attribute;
        }

        public override double[] GetValue(object attribute, int frame) => split(((IAttribute<T>)attribute).GetFrame(frame));
    }
}
