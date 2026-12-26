using Skmr.Editor.App.Cameras;
using Skmr.Editor.App.Files;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.Sound;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components.Docking;
using System;
using System.Linq;

namespace Skmr.Editor.App.ViewModels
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
        public LayoutsViewModel Layouts { get; }
        public FilesViewModel Files { get; }
        public FileDetailsViewModel Details { get; }
        public NotesViewModel Notes { get; }
        public ScriptViewModel Script { get; }
        public ScriptBlocksViewModel Blocks { get; }
        public CompositionsViewModel Compositions { get; }
        public ProfilesViewModel Profiles { get; }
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

        /// <summary>Where the panels of the opened area are</summary>
        public DockLayout Layout => Layouts.Get(OpenArea, Compositions.IsVideo);

        /// <param name="panel">One of <see cref="PanelIds"/></param>
        public bool IsVisible(string panel) => Layout.VisiblePanels.Contains(panel);

        /// <summary>Whether something can be played with the preview or a timeline</summary>
        public bool IsPlaybackVisible => IsVisible(PanelIds.Preview) || IsVisible(PanelIds.Timeline) || IsVisible(PanelIds.Layers);

        /// <summary>false in areas that do not show the video or the motion graphic normally</summary>
        public bool IsCompositionVisible => OpenArea is not (Area.Workspaces or Area.Files or Area.Soundbooth or Area.Director);

        public event Action? OpenAreaChanged;

        /// <summary>Other panels are visible, or the same ones are at another place</summary>
        public event Action? PanelsChanged;

        // It stays the same while the area is closed
        private bool showsGraphics = true;

        /// <param name="microphones">null for the ones of Windows</param>
        /// <param name="cameras">null for the ones of Windows</param>
        public MainViewModel(IMicrophones? microphones = null, ICameras? cameras = null)
        {
            Document = new();
            Workspaces = new(Document);
            Layouts = new(Document);
            var projectFiles = new ProjectFiles(Document);
            Files = new(projectFiles);
            Details = new(projectFiles, Files);
            Notes = new(Document, Files);
            Script = new(Document);
            Blocks = new(Document, Files);
            Compositions = new(Document, Blocks);
            Profiles = new(Files);
            Videos = new(Files, Profiles);
            Sounds = new(Files);
            Playback = new(Document);
            Layers = new(Document);
            Timeline = new(Document, Playback);
            Keyframes = new(Document, Playback, Layers, Timeline);
            Media = new();
            Document.Opened += Media.Clear;
            Clips = new(Document, Layers, Playback, Media, Blocks, Notes);
            Explorer = new(Document, Files, Media, Blocks, Notes);
            Soundbooth = new(Document, Blocks, Media, microphones ?? new WindowsMicrophones(), cameras ?? new WindowsCameras());
            Director = new(Document, Blocks, Files, Media, Videos, Notes);
            Export = new(Document);
            RenderCache = new(Document, Compositions, Playback, Export);

            Notes.TimeRequested += time =>
            {
                Videos.GoTo((int)Math.Round(time.TotalSeconds * VideoViewModel.PositionsPerSecond));
                Sounds.GoTo((int)Math.Round(time.TotalSeconds * SoundViewModel.PositionsPerSecond));
            };
            // While a sound or video is playing several ones can be added without interruption, and named later
            Notes.Added += () =>
            {
                if (!Sounds.IsPlaying && !Videos.IsPlaying) Notes.EditName();
            };
            Notes.NameRequested += ShowNotes;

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
            Document.CompositionOpened += UpdatePanels;
            Layouts.Loaded += UpdatePanels;
            Layouts.Edited += UpdatePanels;
            // Otherwise all of them would be heard
            Playback.IsPlayingChanged += () => StopOthers(Playback, Playback.IsPlaying);
            Director.Playback.IsPlayingChanged += () => StopOthers(Director, Director.Playback.IsPlaying);
            Sounds.Changed += () => StopOthers(Sounds, Sounds.IsPlaying);
            Videos.PlaybackChanged += () => StopOthers(Videos, Videos.IsPlaying);
            Soundbooth.Changed += () => StopOthers(Soundbooth, Soundbooth.Playing is not null);
            UpdatePanels();
        }

        // The name is written in their panel, which can be behind another one or closed
        private void ShowNotes()
        {
            if (Layout.Find(PanelIds.Notes) is null && Layout.Find(PanelIds.File) is { } file) Layout.Move(PanelIds.Notes, file, DockSide.Right);
            Layout.Select(PanelIds.Notes);
        }

        private void StopOthers(object player, bool isPlaying)
        {
            if (!isPlaying) return;
            if (player != Playback) StopPlayback();
            if (player != Director) Director.Stop();
            if (player != Sounds) Sounds.Stop();
            if (player != Videos) Videos.Stop();
            if (player != Soundbooth) Soundbooth.StopPlaying();
        }

        private void StopPlayback()
        {
            if (Playback.IsPlaying) Playback.TogglePlaying();
        }

        /// <summary>Only what is visible has to be up to date, and nothing plays without being visible.</summary>
        private void UpdatePanels()
        {
            Soundbooth.IsReaderVisible = IsVisible(PanelIds.Reader);
            Soundbooth.IsActive = Soundbooth.IsReaderVisible || IsVisible(PanelIds.Passages) || IsVisible(PanelIds.Takes);
            Director.IsActive = IsVisible(PanelIds.Material) || IsVisible(PanelIds.Plan) || IsVisible(PanelIds.Rules) || IsVisible(PanelIds.PlanSettings) || IsVisible(PanelIds.Example);
            Explorer.IsActive = IsVisible(PanelIds.Explorer);
            RenderCache.IsActive = IsPlaybackVisible;
            if (!IsPlaybackVisible) StopPlayback();
            if (!IsVisible(PanelIds.Example)) Director.Stop();
            if (!IsVisible(PanelIds.File))
            {
                Sounds.Stop();
                Videos.Stop();
            }
            if (!Soundbooth.IsReaderVisible && !IsVisible(PanelIds.Takes)) Soundbooth.StopPlaying();
            PanelsChanged?.Invoke();
        }

        public void Open(Area? area)
        {
            if (OpenArea == area) return;
            // It still belongs to the open area
            Soundbooth.Stop();
            OpenArea = area;

            // Only the area for motion graphics shows them, everywhere else the project means the video
            if (area is not null) showsGraphics = area == Area.MotionGraphics;
            if (area == Area.MotionGraphics) Compositions.Continue();
            else if (area is not null) Compositions.Interrupt();
            Sounds.Stop();
            Videos.Stop();
            Director.Stop();
            OpenAreaChanged?.Invoke();
            UpdatePanels();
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
