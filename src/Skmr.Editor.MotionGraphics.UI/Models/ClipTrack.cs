using SkiaSharp;
using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>Draws the clips of a track. Where two of them overlap, the first one fades into the second one.</summary>
    public class ClipTrack(VideoTrack track) : IElement
    {
        private readonly List<Layer> clips = [];

        public VideoTrack Track => track;

        public void Add(Layer clip) => clips.Add(clip);

        public void DrawOn(int frame, SKCanvas canvas)
        {
            var visible = clips.Where(x => x.IsShown && frame >= x.Start && frame < x.End).OrderBy(x => x.Start).ToArray();
            // They prepare or release their files
            foreach (var clip in clips.Except(visible)) clip.DrawOn(frame, canvas);
            if (visible.Length < 2)
            {
                foreach (var clip in visible) clip.DrawOn(frame, canvas);
                return;
            }

            var (first, second) = (visible[0], visible[1]);
            // Between the first and the last picture of the overlap, so that both of them are never completely invisible
            var time = (frame - second.Start + 1) / (double)(first.End - second.Start + 1);
            var weight = (byte)Math.Round(Math.Clamp(second.Fade.GetValue(time), 0, 1) * 255);
            canvas.SaveLayer();
            DrawWeighted(first, frame, canvas, (byte)(255 - weight), SKBlendMode.SrcOver);
            // The sum of both, otherwise the background would be visible in the middle
            DrawWeighted(second, frame, canvas, weight, SKBlendMode.Plus);
            canvas.Restore();
        }

        private static void DrawWeighted(Layer clip, int frame, SKCanvas canvas, byte weight, SKBlendMode mode)
        {
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha(weight), BlendMode = mode };
            canvas.SaveLayer(paint);
            clip.DrawOn(frame, canvas);
            canvas.Restore();
        }

        /// <summary>
        /// Clips can only overlap at their ends: none of them covers another one completely, and there are never more than two at once.
        /// </summary>
        public static bool IsPossible(IEnumerable<(int Start, int End)> clips)
        {
            var sorted = clips.OrderBy(x => x.Start).ToArray();
            for (int i = 1; i < sorted.Length; i++)
            {
                if (sorted[i].Start <= sorted[i - 1].Start || sorted[i].End <= sorted[i - 1].End) return false;
                if (i > 1 && sorted[i].Start < sorted[i - 2].End) return false;
            }
            return true;
        }
    }
}
