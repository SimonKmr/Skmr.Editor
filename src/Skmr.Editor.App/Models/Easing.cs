using Skmr.Editor.Data;
using Skmr.Editor.MotionGraphics;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Models
{
    /// <summary>
    /// How a value changes between a keyframe and the next one, or a clip fades into the next one: a Bezier curve from (0, 0) to (1, 1)
    /// with two handles. X is the time and Y how much of the change has happened, below 0 and above 1 it goes beyond the values.
    /// </summary>
    public sealed record Easing
    {
        public const double MinimumY = -0.6;
        public const double MaximumY = 1.6;

        private const double Third = 1 / 3.0;

        public static Easing Linear { get; } = new(Third, Third, 2 * Third, 2 * Third);
        public static Easing EaseInOut { get; } = new(Third, 0, 2 * Third, 1);
        public static Easing EaseIn { get; } = new(Third, 0, 2 * Third, 0);
        public static Easing EaseOut { get; } = new(Third, 1, 2 * Third, 1);
        /// <summary>Goes a little too far and comes back</summary>
        public static Easing Overshoot { get; } = new(0.34, 1.56, 0.64, 1);
        /// <summary>The value jumps at the end</summary>
        public static Easing Hold { get; } = new(0, 0, 1, 0) { IsHold = true };

        /// <summary>Their names are part of the project file.</summary>
        public static IReadOnlyDictionary<string, Easing> Presets { get; } = new Dictionary<string, Easing>
        {
            [nameof(Linear)] = Linear,
            [nameof(EaseInOut)] = EaseInOut,
            [nameof(EaseIn)] = EaseIn,
            [nameof(EaseOut)] = EaseOut,
            [nameof(Overshoot)] = Overshoot,
            [nameof(Hold)] = Hold,
        };

        public double X1 { get; }
        public double Y1 { get; }
        public double X2 { get; }
        public double Y2 { get; }
        public bool IsHold { get; private init; }

        /// <returns>null for a curve of its own</returns>
        public string? Name => Presets.FirstOrDefault(x => x.Value == this).Key;

        private Easing(double x1, double y1, double x2, double y2) => (X1, Y1, X2, Y2) = (x1, y1, x2, y2);

        /// <summary>Outside of the possible values the closest curve is used.</summary>
        public static Easing Create(double x1, double y1, double x2, double y2)
        {
            static double Limit(double value, double minimum, double maximum) => double.IsNaN(value) ? 0 : Math.Clamp(value, minimum, maximum);
            // With other times there would be several values at once
            return new(Limit(x1, 0, 1), Limit(y1, MinimumY, MaximumY), Limit(x2, 0, 1), Limit(y2, MinimumY, MaximumY));
        }

        /// <param name="time">From 0 to 1</param>
        public double GetValue(double time)
        {
            if (time <= 0) return 0;
            if (time >= 1) return 1;
            return IsHold ? 0 : GetBezier(Y1, Y2, FindPosition(time));
        }

        public Func<float, float> ToTransition() => this == Linear ? Function.Linear : x => (float)GetValue(x);

        private static double GetBezier(double first, double second, double position)
        {
            var rest = 1 - position;
            return 3 * rest * rest * position * first + 3 * rest * position * position * second + position * position * position;
        }

        // The time never goes back along the curve, so that the position can be enclosed
        private double FindPosition(double time)
        {
            if (X1 == Third && X2 == 2 * Third) return time;
            var (low, high) = (0.0, 1.0);
            for (int i = 0; i < 40; i++)
            {
                var middle = (low + high) / 2;
                if (GetBezier(X1, X2, middle) < time) low = middle;
                else high = middle;
            }
            return (low + high) / 2;
        }
    }
}
