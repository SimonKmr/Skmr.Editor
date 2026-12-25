using SkiaSharp;
using Skmr.Editor.Data;
using Skmr.Editor.MotionGraphics.Attributes;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.Structs;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>A sound without a picture. Like the sound of a video it is mixed separately.</summary>
    public class Audio : ITimedElement
    {
        public string AudioPath { get; set; } = "";

        /// <summary>In percent of the original volume</summary>
        public IAttribute<AFloat> Volume { get; set; } = new StaticAttribute<AFloat>(new AFloat(100));

        /// <summary>Time in the file at which the layer begins, in seconds</summary>
        public float AudioStart { get; set; }

        float ITimedElement.SourceStart { get => AudioStart; set => AudioStart = value; }
        int ITimedElement.FirstFrame { get; set; }

        public void DrawOn(int frame, SKCanvas canvas) { }
        public void Prepare(int frame) { }
        public void Release() { }
    }
}
