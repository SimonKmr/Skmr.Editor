using SkiaSharp;
using Skmr.Editor.Data;
using Skmr.Editor.MotionGraphics.Attributes;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.Structs;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>
    /// Shows another composition of the project. It can be used several times, each time with its own content.
    /// </summary>
    public class Graphic : ITimedElement
    {
        private TemplateContent content = new("");

        /// <summary>Name of the composition</summary>
        public string Composition { get; set; } = "";

        /// <summary>Replaces the placeholder in the composition, like <see cref="Picture"/></summary>
        public string Text { get; set; } = "";
        public string Picture { get; set; } = "";

        /// <summary>Distance to the original place</summary>
        public IAttribute<Vec2D> Position { get; set; } = new StaticAttribute<Vec2D>(new Vec2D(0, 0));

        /// <summary>In percent, the center stays where it is</summary>
        public IAttribute<AFloat> Scale { get; set; } = new StaticAttribute<AFloat>(new AFloat(100));

        /// <summary>In percent</summary>
        public IAttribute<AFloat> Opacity { get; set; } = new StaticAttribute<AFloat>(new AFloat(100));

        /// <summary>Time in the composition at which the layer begins, in seconds</summary>
        public float GraphicStart { get; set; }

        float ITimedElement.SourceStart { get => GraphicStart; set => GraphicStart = value; }
        public int FirstFrame { get; set; }

        internal Project? Project { get; set; }
        internal SequenceContext Context { get; set; } = SequenceContext.Default;

        /// <summary>null if it does not exist, or if it contains itself</summary>
        public Composition? Source => Project?.FindTemplate(Composition) is { } found && !Context.Parents.Contains(found) ? found : null;

        /// <summary>First visible frame of the composition</summary>
        public int SourceFrame => (int)Math.Round(GraphicStart * (Project?.Fps ?? 0));

        /// <summary>Own copies of the layers, because the same composition can be visible several times at different frames.</summary>
        public IEnumerable<Layer> GetLayers()
        {
            if (Source is not Composition source) return [];
            if (content.Text != Text || content.Picture != Picture) content = new TemplateContent(Text, Picture);
            return source.Layers.Select(x => content.Fill(Project!, x, isCopy: true));
        }

        public void Prepare(int frame)
        {
            var inner = frame - FirstFrame + SourceFrame;
            foreach (var layer in GetPreparedLayers().Where(x => x.IsShown && inner >= x.Start && inner < x.End))
            {
                if (layer.Element is ITimedElement timed) timed.Prepare(inner);
            }
        }

        // Only a sequence tells the layers how to open their files
        private Layer[] GetPreparedLayers()
        {
            if (Source is not Composition source) return [];
            var layers = GetLayers().ToArray();
            Project!.CreateSequence(source, layers, Context);
            return layers;
        }

        public void Release()
        {
            foreach (var timed in content.Copies.Select(x => x.Element).OfType<ITimedElement>()) timed.Release();
        }

        public void DrawOn(int frame, SKCanvas canvas)
        {
            var opacity = Math.Clamp(Opacity.GetFrame(frame).value / 100, 0, 1);
            var scale = Scale.GetFrame(frame).value / 100;
            var inner = frame - FirstFrame + SourceFrame;
            if (opacity == 0 || scale == 0 || Source is not Composition source || inner < 0 || inner >= source.Length) return;

            var position = Position.GetFrame(frame);
            var (width, height) = (Project!.Width, Project.Height);
            canvas.Save();
            canvas.Translate(position.x + width / 2f, position.y + height / 2f);
            canvas.Scale(scale);
            canvas.Translate(-width / 2f, -height / 2f);
            // What is outside of the composition is also not visible in it
            canvas.ClipRect(SKRect.Create(width, height));

            // An own layer, because a sequence clears its background
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(opacity * 255)) };
            canvas.SaveLayer(paint);
            Project.CreateSequence(source, GetLayers(), Context).DrawOn(inner, canvas);
            canvas.Restore();
            canvas.Restore();
        }
    }
}
