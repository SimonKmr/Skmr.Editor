using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.Data.Interfaces;

namespace Skmr.Editor.Engine.Renderer
{
    /// <summary>
    /// Makes RGBA sources usable for <see cref="Renderer"/> by blending them onto a background color.
    /// </summary>
    /// <param name="background">Visible where the source is transparent, black by default</param>
    public class RgbaToRgbAdapter(IRenderable<RGBA> source, RGB background = default) : IRenderable<RGB>
    {
        public IRenderable<RGBA> Source { get; } = source;
        public RGB Background { get; } = background;

        public Frame<RGB> GetFrame(int frame)
        {
            var input = Source.GetFrame(frame);
            var result = new Frame<RGB>(input.Width, input.Height);

            var inputPixels = input.GetSpan();
            var resultPixels = result.GetSpan();

            for (int i = 0; i < inputPixels.Length; i++)
            {
                resultPixels[i] = inputPixels[i].ToRgb(Background);
            }

            return result;
        }
    }
}
