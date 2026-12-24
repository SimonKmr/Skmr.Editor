using Avalonia;
using System;
using System.Runtime.InteropServices;

namespace Skmr.Editor.MotionGraphics.UI.Views.Element
{
    /// <summary>Reads and moves the mouse cursor, which Avalonia does not offer. Only available on Windows.</summary>
    internal static class MouseCursor
    {
        /// <summary>In pixels of the screen, null when it is not available</summary>
        public static PixelPoint? Position
            => OperatingSystem.IsWindows() && GetCursorPos(out var point) ? new PixelPoint(point.X, point.Y) : null;

        public static void MoveTo(PixelPoint position)
        {
            if (OperatingSystem.IsWindows()) SetCursorPos(position.X, position.Y);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out NativePoint point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetCursorPos(int x, int y);
    }
}
