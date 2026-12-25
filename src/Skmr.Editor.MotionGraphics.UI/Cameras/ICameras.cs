using System;
using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Cameras
{
    /// <param name="Pixels">Blue, green, red and alpha of every pixel, row by row. They are never changed afterwards.</param>
    public record CameraFrame(int Width, int Height, byte[] Pixels);

    /// <summary>The webcams with which a video can be recorded</summary>
    public interface ICameras
    {
        /// <summary>The ones that are connected now</summary>
        IReadOnlyList<string> GetNames();

        /// <summary>Returns immediately, opening a camera can take seconds. Both callbacks are called by another thread.</summary>
        /// <param name="failed">Why there are no pictures, or no more pictures. Nothing follows afterwards.</param>
        /// <returns>Takes pictures until it is disposed. One that is already on its way can still follow.</returns>
        IDisposable Open(string name, Action<CameraFrame> received, Action<string> failed);
    }
}
