using Avalonia.Platform.Storage;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    internal static class FileTypes
    {
        /// <summary>What the engine can read</summary>
        public static IReadOnlyList<string> VideoExtensions { get; } = [".mp4", ".mkv", ".mov", ".m4v"];

        public static FilePickerFileType Videos { get; } = new("Videos (H.264)") { Patterns = VideoExtensions.Select(x => "*" + x).ToArray() };
    }
}
