using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.Cameras;
using Skmr.Editor.MotionGraphics.UI.Sound;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>The parts of the editor that can be opened with the menu at the left side, or with Ctrl and their number</summary>
    public enum Area { Workspaces, Files, MotionGraphics, Soundbooth, Director, NonlinearEditor, Export }

    /// <summary>
    /// Connects the parts of the editor. Each of them has its own view model, this one only knows which area is open.
    /// </summary>
    public class MainViewModel
    {
        public DocumentViewModel Document { get; }
        public WorkspacesViewModel Workspaces { get; }
        public FilesViewModel Files { get; }
        public FileDetailsViewModel Details { get; }
        public ScriptViewModel Script { get; }
        public ScriptBlocksViewModel Blocks { get; }
        public CompositionsViewModel Compositions { get; }
        public VideosViewModel Videos { get; }
        public SoundsViewModel Sounds { get; }
        public PlaybackViewModel Playback { get; }
        public LayersViewModel Layers { get; }
        public TimelineViewModel Timeline { get; }
        public KeyframesViewModel Keyframes { get; }
        public MediaViewModel Media { get; }
        public ClipsViewModel Clips { get; }
        public ExplorerViewModel Explorer { get; }
        public SoundboothViewModel Soundbooth { get; }
        public DirectorViewModel Director { get; }
        public ExportViewModel Export { get; }
        public RenderCacheViewModel RenderCache { get; }

        /// <summary>null when the area is closed to have more space for the preview</summary>
        public Area? OpenArea { get; private set; } = Area.MotionGraphics;

        /// <summary>false when the area replaces the preview and the timeline</summary>
        public bool IsCompositionVisible => OpenArea is not (Area.Workspaces or Area.Files or Area.Soundbooth or Area.Director);

        public event Action? OpenAreaChanged;

        // It stays the same while the area is closed
        private bool showsGraphics = true;

        /// <param name="microphones">null for the ones of Windows</param>
        /// <param name="cameras">null for the ones of Windows</param>
        public MainViewModel(IMicrophones? microphones = null, ICameras? cameras = null)
        {
            Document = new();
            Workspaces = new(Document);
            Files = new(Document);
            Details = new(Document, Files);
            Script = new(Document);
            Blocks = new(Document, Files);
            Compositions = new(Document, Blocks);
            Videos = new(Files);
            Sounds = new(Files);
            Playback = new(Document);
            Layers = new(Document);
            Timeline = new(Document, Playback);
            Keyframes = new(Document, Playback, Layers, Timeline);
            Media = new(Document);
            Clips = new(Document, Layers, Playback, Media, Blocks);
            Explorer = new(Document, Files, Media, Blocks);
            Soundbooth = new(Document, Blocks, Media, microphones ?? new WindowsMicrophones(), cameras ?? new WindowsCameras());
            Director = new(Document, Blocks, Files, Media, Videos);
            Export = new(Document);
            RenderCache = new(Document, Compositions, Playback, Export);

            // Last, so that all others already know the restored project
            Document.Restored += old =>
            {
                // Otherwise nothing would seem to happen
                if (!IsCompositionVisible || OpenArea == Area.Export || Compositions.FindRestored(old) is not Composition changed || changed == Compositions.Current) return;
                if (Compositions.IsVideo == (changed == Document.Project.Main)) Compositions.Open(changed);
                else if (Compositions.IsVideo) EditTemplate(changed, null);
                else Open(Area.NonlinearEditor);
            };
            Document.Opened += () =>
            {
                if (showsGraphics) Compositions.OpenFirst();
            };
            Compositions.Continue();
            RenderCache.IsActive = IsCompositionVisible;
        }

        public void Open(Area? area)
        {
            if (OpenArea == area) return;
            // Completes a recording, which still belongs to the open area
            if (area != Area.Soundbooth) Soundbooth.IsActive = false;
            OpenArea = area;

            // Only the area for motion graphics shows them, everywhere else the project means the video
            if (area is not null) showsGraphics = area == Area.MotionGraphics;
            if (area == Area.MotionGraphics) Compositions.Continue();
            else if (area is not null) Compositions.Interrupt();
            if (!IsCompositionVisible && Playback.IsPlaying) Playback.TogglePlaying();
            Sounds.Stop();
            if (area == Area.Soundbooth) Soundbooth.IsActive = true;
            Director.IsActive = area == Area.Director;
            RenderCache.IsActive = IsCompositionVisible;
            OpenAreaChanged?.Invoke();
        }

        /// <summary>Opens the area, or closes it when it is already open.</summary>
        public void Toggle(Area area) => Open(OpenArea == area ? null : area);

        /// <summary>Edits a template. It is shown with the content of a block, but the changes apply to all blocks that use it.</summary>
        public void EditTemplate(Composition template, TemplateContent? content)
        {
            Compositions.Open(template, content);
            Open(Area.MotionGraphics);
        }

        /// <summary>Edits the composition of a graphic with the content that it has there.</summary>
        public void EditGraphic(Graphic graphic)
        {
            if (Document.Project.FindTemplate(graphic.Composition) is Composition source) EditTemplate(source, new TemplateContent(graphic.Text, graphic.Picture));
        }

        /// <summary>Replaces the video with the one of the director and shows it.</summary>
        public void CreateVideo()
        {
            if (!Director.CanCreateVideo) return;
            Layers.Select(null);
            Director.CreateVideo();
            Playback.GoTo(0);
            Open(Area.NonlinearEditor);
        }

        /// <summary>Adds an element and shows its properties.</summary>
        public void AddElement(string type)
        {
            Open(Area.MotionGraphics);
            Layers.Add(type);
        }

        /// <summary>Uses another composition in the edited one.</summary>
        public void AddGraphic(string name)
        {
            Document.CompleteInput();
            if (Compositions.Insertable.FirstOrDefault(x => x.Name == name) is Composition composition) Layers.AddGraphic(composition, Playback.CurrentFrame);
        }
    }
}
