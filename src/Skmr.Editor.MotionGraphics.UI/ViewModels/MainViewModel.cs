using Skmr.Editor.MotionGraphics.UI.Models;
using System;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>The parts of the editor that can be opened with the menu at the left side, or with Ctrl and their number</summary>
    public enum Area { Workspaces, Videos, MotionGraphics, Export, Script }

    /// <summary>
    /// Connects the parts of the editor. Each of them has its own view model, this one only knows which area is open.
    /// </summary>
    public class MainViewModel
    {
        public DocumentViewModel Document { get; }
        public WorkspacesViewModel Workspaces { get; }
        public ScriptViewModel Script { get; }
        public VideosViewModel Videos { get; }
        public PlaybackViewModel Playback { get; }
        public LayersViewModel Layers { get; }
        public TimelineViewModel Timeline { get; }
        public KeyframesViewModel Keyframes { get; }
        public ExportViewModel Export { get; }

        /// <summary>null when the area is closed to have more space for the preview</summary>
        public Area? OpenArea { get; private set; } = Area.MotionGraphics;

        /// <summary>false when the area replaces the preview and the timeline</summary>
        public bool IsCompositionVisible => OpenArea is not (Area.Workspaces or Area.Videos or Area.Script);

        public event Action? OpenAreaChanged;

        public MainViewModel()
        {
            Document = new();
            Workspaces = new(Document);
            Script = new(Document);
            Videos = new(Document);
            Playback = new(Document);
            Layers = new(Document);
            Timeline = new(Document, Playback);
            Keyframes = new(Document, Playback, Layers, Timeline);
            Export = new(Document);

            Workspaces.CurrentChanged += () =>
            {
                if (OpenArea is Area area && !IsAvailable(area)) Open(Area.Workspaces);
            };
        }

        /// <summary>Some areas only belong to certain workspaces.</summary>
        public bool IsAvailable(Area area) => area != Area.Script || Workspaces.Current == Workspace.VideoEssay;

        public void Open(Area? area)
        {
            if (OpenArea == area || area is Area opened && !IsAvailable(opened)) return;
            OpenArea = area;
            if (!IsCompositionVisible && Playback.IsPlaying) Playback.TogglePlaying();
            OpenAreaChanged?.Invoke();
        }

        /// <summary>Opens the area, or closes it when it is already open.</summary>
        public void Toggle(Area area) => Open(OpenArea == area ? null : area);

        /// <summary>Adds an element and shows its properties.</summary>
        public void AddElement(string type)
        {
            Layers.Add(type);
            Open(Area.MotionGraphics);
        }
    }
}
