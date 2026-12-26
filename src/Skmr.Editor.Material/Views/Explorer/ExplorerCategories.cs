using Skmr.Editor.Material.Files;
using Skmr.Editor.UI.Components.Explorer;

namespace Skmr.Editor.Material.Views.Explorer
{
    /// <summary>The kinds of files in every explorer</summary>
    public static class ExplorerCategories
    {
        public static ExplorerCategory Videos { get; } = new("Videos", "M2,3 H18 V17 H2 Z M8,7 L13,10 L8,13 Z");
        public static ExplorerCategory Audio { get; } = new("Audio", "M3,8 V12 M6.5,5 V15 M10,2 V18 M13.5,6 V14 M17,8 V12");
        public static ExplorerCategory Pictures { get; } = new("Pictures", "M2,3 H18 V17 H2 Z M2,14 L7,9 L11,13 L14,10 L18,14 M13,6.5 H14");
        public static ExplorerCategory Scripts { get; } = new("Scripts", "M4,2 H16 V18 H4 Z M7,6 H13 M7,10 H13 M7,14 H11");

        public static ExplorerCategory Get(FileKind kind) => kind switch
        {
            FileKind.Video => Videos,
            FileKind.Audio => Audio,
            FileKind.Picture => Pictures,
            _ => Scripts,
        };
    }
}
