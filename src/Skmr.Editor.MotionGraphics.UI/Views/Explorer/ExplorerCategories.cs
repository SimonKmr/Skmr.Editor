using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.UI.Components.Explorer;

namespace Skmr.Editor.MotionGraphics.UI.Views.Explorer
{
    /// <summary>The kinds of content in every explorer of the program</summary>
    internal static class ExplorerCategories
    {
        public static ExplorerCategory Videos { get; } = new("Videos", "M2,3 H18 V17 H2 Z M8,7 L13,10 L8,13 Z");
        public static ExplorerCategory Audio { get; } = new("Audio", "M3,8 V12 M6.5,5 V15 M10,2 V18 M13.5,6 V14 M17,8 V12");
        public static ExplorerCategory Pictures { get; } = new("Pictures", "M2,3 H18 V17 H2 Z M2,14 L7,9 L11,13 L14,10 L18,14 M13,6.5 H14");
        public static ExplorerCategory Scripts { get; } = new("Scripts", "M4,2 H16 V18 H4 Z M7,6 H13 M7,10 H13 M7,14 H11");
        public static ExplorerCategory MotionGraphics { get; } = new("Motion graphics", "M3,3 H8 V8 H3 Z M12,3 H17 V8 H12 Z M3,12 H8 V17 H3 Z M12,14.5 H17 M14.5,12 V17");

        public static ExplorerCategory Recordings { get; } = new("Recordings", "M7,5 A3,3 0 0 1 13,5 V10 A3,3 0 0 1 7,10 Z M4,9 V10 A6,6 0 0 0 16,10 V9 M10,16 V18 M7,18 H13");

        public static ExplorerCategory Get(FileKind kind) => kind switch
        {
            FileKind.Video => Videos,
            FileKind.Audio => Audio,
            FileKind.Picture => Pictures,
            _ => Scripts,
        };
    }
}
