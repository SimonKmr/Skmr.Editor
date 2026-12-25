using System.Collections.Generic;

namespace Skmr.Editor.App.ViewModels
{
    /// <summary>The panels of all areas. They are saved in layout files and must not change.</summary>
    public static class PanelIds
    {
        /// <summary>The picture of the video or of the motion graphic</summary>
        public const string Preview = "preview";

        // Of a motion graphic
        public const string Composition = "composition", Easing = "easing", Layers = "layers";

        // Of the video
        public const string Timeline = "timeline", Explorer = "explorer", Clip = "clip";

        public const string FileList = "files", File = "file", Notes = "notes";
        public const string Passages = "passages", Reader = "reader", Takes = "takes";
        public const string Material = "material", Plan = "plan", Rules = "rules", PlanSettings = "planSettings", Example = "example";
        public const string Workspaces = "workspaces", Export = "export";

        /// <summary>The project shows a motion graphic only in its own area, everywhere else it means the video.</summary>
        private static readonly HashSet<string> graphicPanels = [Composition, Easing, Layers];
        private static readonly HashSet<string> videoPanels = [Timeline, Explorer, Clip];
        private static readonly HashSet<string> fixedPanels = [Workspaces, Export];

        public static bool IsAllowed(string panel, Area area)
        {
            if (fixedPanels.Contains(panel)) return false;
            return area == Area.MotionGraphics ? !videoPanels.Contains(panel) : !graphicPanels.Contains(panel);
        }
    }
}
