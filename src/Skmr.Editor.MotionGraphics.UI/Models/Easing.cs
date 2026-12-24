using System;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>How the value changes between a keyframe and the next one</summary>
    public enum Easing
    {
        Linear,
        EaseInOut,
        EaseIn,
        EaseOut,
        Hold,
    }

    public static class EasingFunctions
    {
        public static Func<float, float> ToTransition(this Easing easing) => easing switch
        {
            Easing.EaseInOut => x => x * x * (3 - 2 * x),
            Easing.EaseIn => x => x * x * x,
            Easing.EaseOut => Function.Cubic,
            Easing.Hold => _ => 0,
            _ => Function.Linear,
        };
    }
}
