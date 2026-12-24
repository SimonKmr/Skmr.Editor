using Skmr.Editor.Data.Interfaces;

namespace Skmr.Editor.Engine.Renderer
{
    public interface IRenderer<T> where T : IColorModel
    {
        IRenderable<T> Sequence { get; }
        public void Render();
        public Action<int, byte[]> FrameRendered { get; set; }
    }
}
