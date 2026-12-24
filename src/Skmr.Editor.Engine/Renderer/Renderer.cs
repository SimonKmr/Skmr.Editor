using Skmr.Editor.Data.Colors;
using Skmr.Editor.Data.Interfaces;
using Skmr.Editor.Engine.Codecs;

namespace Skmr.Editor.Engine.Renderer
{
    public class Renderer(IRenderable<RGB> sequence, IVideoEncoder encoder)
    {
        public IRenderable<RGB> Sequence { get; private set; } = sequence;
        public IVideoEncoder Encoder { get; private set; } = encoder;
        public int StartFrame { get; set; }
        public int EndFrame { get; set; }
        public int MaxThreads { get; private set; } = 4;
        public Action<int, byte[]> FrameRendered { get; set; } = delegate { };

        public void Render()
        {
            var frameIndex = 0;
            for (int i = StartFrame; i < EndFrame; i++)
            {
                RenderFrame(frameIndex);
                frameIndex++;
            }
            Encoder.Flush();

            // render remaining Frames
            throw new NotImplementedException();

            while (true)
            {
                var state = Encoder.TryEncode(null, out var result);
                FrameRendered(frameIndex, result);
                frameIndex++;
            }
        }

        public byte[]? RenderFrame(int frame)
        {
            var currentFrame = Sequence.GetFrame(frame);
            Encoder.TryEncode(currentFrame, out var result);

            if (result is not null)
            {
                FrameRendered(frame, result);
            }

            return result;
        }
    }
}
