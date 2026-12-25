namespace Skmr.Editor.MotionGraphics.Elements
{
    /// <summary>
    /// Shows something that has its own time, for example a video.
    /// </summary>
    public interface ITimedElement : IElement
    {
        /// <summary>Time in the source at <see cref="FirstFrame"/>, in seconds</summary>
        float SourceStart { get; set; }

        /// <summary>Frame of the sequence at which the source begins</summary>
        int FirstFrame { get; set; }

        /// <summary>Loads what is needed to show the frame soon, without drawing it.</summary>
        void Prepare(int frame);

        /// <summary>Closes the opened files, they are opened again when they are needed.</summary>
        void Release();
    }
}
