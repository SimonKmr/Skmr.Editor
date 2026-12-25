using SkiaSharp;
using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>Draws the clips of a track. Where two of them overlap, the first one fades into the second one. At their other ends they can fade in and out.</summary>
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
            if (visible.Length == 0) return;
            if (visible.Length < 2)
            {
                var weightOfClip = GetWeight(visible[0], frame);
                if (weightOfClip == 255) visible[0].DrawOn(frame, canvas);
                else DrawWeighted(visible[0], frame, canvas, weightOfClip, SKBlendMode.SrcOver);
                return;
            }

            var (first, second) = (visible[0], visible[1]);
            // Between the first and the last picture of the overlap, so that both of them are never completely invisible
            var weight = ToByte(second.Fade.GetValue(GetTime(frame, second.Start, first.End)));
            canvas.SaveLayer();
            DrawWeighted(first, frame, canvas, (byte)(255 - weight), SKBlendMode.SrcOver);
            // The sum of both, otherwise the background would be visible in the middle
            DrawWeighted(second, frame, canvas, weight, SKBlendMode.Plus);
            canvas.Restore();
        }

        private static double GetTime(int frame, int start, int end) => (frame - start + 1) / (double)(end - start + 1);

        private static byte ToByte(double weight) => (byte)Math.Round(Math.Clamp(weight, 0, 1) * 255);

        // Without another clip at the same time
        private byte GetWeight(Layer clip, int frame)
        {
            if (clip.FadeInLength == 0 && clip.FadeOutLength == 0) return 255;
            var previous = clips.Where(x => x.Start < clip.Start).MaxBy(x => x.Start);
            var next = clips.Where(x => x.Start > clip.Start).MinBy(x => x.Start);
            var (first, last) = GetFade(clip, previous, next);
            if (frame < first && !IsOverlapping(previous, clip)) return ToByte(clip.Fade.GetValue(GetTime(frame, clip.Start, first)));
            if (frame >= last && !IsOverlapping(clip, next)) return ToByte(1 - clip.FadeOut.GetValue(GetTime(frame, last, clip.End)));
            return 255;
        }

        /// <param name="first">Begins earlier than the other one</param>
        public static bool IsOverlapping(Layer? first, Layer? second) => first is not null && second is not null && first.End > second.Start;

        /// <param name="previous">The clip before it on the same track, null if it is the first one</param>
        /// <returns>
        /// The end of the fade at the beginning of the clip, and the beginning of the one at its end. Without fades these are its start and its end.
        /// If there is not enough space for its own fades, both become shorter.
        /// </returns>
        public static (int First, int Last) GetFade(Layer clip, Layer? previous, Layer? next)
        {
            var isFadingIn = !IsOverlapping(previous, clip);
            var isFadingOut = !IsOverlapping(clip, next);
            var first = isFadingIn ? clip.Start : Math.Min(clip.End, previous!.End);
            var last = isFadingOut ? clip.End : Math.Max(first, next!.Start);
            long length = isFadingIn ? clip.FadeInLength : 0;
            var sum = length + (isFadingOut ? clip.FadeOutLength : 0);
            var space = last - first;
            if (sum <= space) return (first + (int)length, last - (int)(sum - length));
            var middle = first + (int)(length * space / sum);
            return (middle, middle);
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
