namespace Skmr.Editor.MotionGraphics.Elements
{
    /// <summary>Keeps something large in memory, for example a picture.</summary>
    public interface IReleasable : IElement
    {
        /// <summary>Closes the opened files, they are opened again when they are needed.</summary>
        void Release();
    }
}
