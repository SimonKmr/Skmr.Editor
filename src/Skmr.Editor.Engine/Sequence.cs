using Skmr.Editor.Data.Interfaces;

namespace Skmr.Editor.Engine
{
    public class Sequence : ISequence
    {
        public int StartFrame { get; set; }
        public int EndFrame { get; set; }

        public void Render()
        {
            throw new NotImplementedException();
        }
    }
}
