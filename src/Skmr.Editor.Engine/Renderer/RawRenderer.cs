using Skmr.Editor.Data.Interfaces;

namespace Skmr.Editor.Engine.Renderer
{
    public class RawRenderer<T>(IRenderable<T> sequence) : IRenderer<T> where T : IColorModel
    {
        public int StartFrame { get; set; }
        public int EndFrame { get; set; }
        public int MaxThreads { get; private set; } = 4;
        public Action<int, byte[]> FrameRendered { get; set; } = delegate { };
        public IRenderable<T> Sequence { get; set; } = sequence;

        public void Render()
        {
            Parallel.For(StartFrame, EndFrame, new ParallelOptions() { MaxDegreeOfParallelism = MaxThreads }, (i, state) =>
            {
                var bytes = RenderFrame(i);
                this.FrameRendered(i, bytes);
            });
        }

        public byte[] RenderFrame(int frame)
        {
            var currentFrame = Sequence.GetFrame(frame);
            var pixels = currentFrame.GetSpan();

            var result = new byte[pixels.Length * T.SizeInBytes];
            var destination = result.AsSpan();

            var position = 0;
            foreach (var pixel in pixels)
            {
                pixel.WriteTo(destination, position);
                position += T.SizeInBytes;
            }

            return result;
        }
    }
}
