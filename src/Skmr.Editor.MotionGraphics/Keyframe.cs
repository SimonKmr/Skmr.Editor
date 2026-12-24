namespace Skmr.Editor.MotionGraphics
{
    public class Keyframe<T>
    {
        public required T Value { get; set; }
        public required int Frame { get; set; }
        public required Func<float, float> Transition { get; set; }
    }
}
