using Skmr.Editor.UI.Components.Explorer;

namespace Skmr.Editor.App.Views.Explorer
{
    /// <summary>What only exists in a project, in addition to its files</summary>
    internal static class ProjectCategories
    {
        public static ExplorerCategory MotionGraphics { get; } = new("Motion graphics", "M3,3 H8 V8 H3 Z M12,3 H17 V8 H12 Z M3,12 H8 V17 H3 Z M12,14.5 H17 M14.5,12 V17");
        public static ExplorerCategory Recordings { get; } = new("Recordings", "M7,5 A3,3 0 0 1 13,5 V10 A3,3 0 0 1 7,10 Z M4,9 V10 A6,6 0 0 0 16,10 V9 M10,16 V18 M7,18 H13");
    }
}
