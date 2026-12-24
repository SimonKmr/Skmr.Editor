using Avalonia;
using System;
using System.Runtime.InteropServices;

namespace Skmr.Editor.MotionGraphics.UI.Views.Element
{
    /// <summary>Reads, moves and hides the mouse cursor, which Avalonia does not offer. Only available on Windows.</summary>
    internal static class MouseCursor
    {
        /// <summary>In pixels of the screen, null when it is not available</summary>
        public static PixelPoint? Position
            => OperatingSystem.IsWindows() && GetCursorPos(out var point) ? new PixelPoint(point.X, point.Y) : null;

        private static bool isVisible = true;

        /// <summary>Avalonia can hide the cursor too, but not while a mouse button is pressed.</summary>
        public static bool IsVisible
        {
            get => isVisible;
            set
            {
                // Windows counts the calls, therefore only changes are passed on
                if (value == isVisible || !OperatingSystem.IsWindows()) return;
                isVisible = value;
                ShowCursor(value);
            }
        }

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

        [DllImport("user32.dll")]
        private static extern int ShowCursor([MarshalAs(UnmanagedType.Bool)] bool isVisible);
    }
}
