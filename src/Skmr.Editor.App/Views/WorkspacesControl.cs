using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.UI.Components.Navigation;

namespace Skmr.Editor.App.Views
{
    /// <summary>The page on which the workspace of the project is chosen.</summary>
    internal class WorkspacesControl : CardPage<Workspace>
    {
        // New workspaces only have to be added here and to the enum
        private static readonly CardItem<Workspace>[] items =
        [
            new(Workspace.General, "General", "All tools, nothing prepared", "M2,2 H8 V8 H2 Z M12,2 H18 V8 H12 Z M2,12 H8 V18 H2 Z M12,12 H18 V18 H12 Z"),
            new(Workspace.Travel, "Travel", "Days and places become chapters", "M10,18 C5,12 4,10 4,7.5 A6,6 0 0 1 16,7.5 C16,10 15,12 10,18 Z M8,7.5 A2,2 0 1 1 12,7.5 A2,2 0 1 1 8,7.5 Z"),
            new(Workspace.VideoEssay, "Video essay", "Your text and voice lead the video", "M4,2 H16 V18 H4 Z M7,6 H13 M7,10 H13 M7,14 H11"),
            new(Workspace.Gaming, "Gaming", "Highlights out of long recordings", "M6,5 H14 C18,5 19,15 16.5,15 C15,15 14,12 13,12 H7 C6,12 5,15 3.5,15 C1,15 2,5 6,5 Z M7,7 V10 M5.5,8.5 H8.5 M13,8.5 H13.5"),
            new(Workspace.Tutorial, "Tutorial", "Step by step with screen recordings", "M2,3 H18 V14 H2 Z M7,18 H13 M10,14 V18 M6,8.5 L9,11 L14,6"),
            new(Workspace.MusicVideo, "Music video", "Cuts follow the beat", "M7,15 V4 L16,2 V13 M2,15 A2.5,2.5 0 1 1 7,15 A2.5,2.5 0 1 1 2,15 Z M11,13 A2.5,2.5 0 1 1 16,13 A2.5,2.5 0 1 1 11,13 Z"),
            new(Workspace.Podcast, "Podcast", "Several cameras, one conversation", "M7,5 A3,3 0 0 1 13,5 V10 A3,3 0 0 1 7,10 Z M4,9 V10 A6,6 0 0 0 16,10 V9 M10,16 V18 M7,18 H13"),
            new(Workspace.Short, "Short", "Vertical and under a minute", "M6,2 H14 V18 H6 Z M9,8 L12,10 L9,12 Z"),
            new(Workspace.Family, "Family", "Birthdays, holidays, everyday life", "M10,17 C4,12 2,10 2,7 A4,4 0 0 1 10,6 A4,4 0 0 1 18,7 C18,10 16,12 10,17 Z"),
        ];

        public WorkspacesControl(WorkspacesViewModel vm)
            : base("Workspaces", "What do you want to make? You can switch at any time, the content of the project stays the same.", items, vm.Select)
        {
            void Update() => Show(vm.Current);
            vm.CurrentChanged += Update;
            Update();
        }
    }
}
