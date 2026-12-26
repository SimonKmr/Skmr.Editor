using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components.Docking;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.App.ViewModels
{
    /// <summary>The numbers are the keys that open them.</summary>
    public enum Area { Workspaces, Library, Review, Analysis, Analyzers }

    /// <summary>The panels of all areas. They are saved in the settings and must not change.</summary>
    public static class PanelIds
    {
        public const string Workspaces = "workspaces";
        public const string Folders = "folders", Files = "files", Selection = "selection", Metadata = "metadata";
        public const string FileList = "fileList", Viewer = "viewer", Notes = "notes", Timeline = "timeline";
        public const string Folder = "folder", Queue = "queue";
        public const string Analyzers = "analyzers", Analyzer = "analyzer";
    }

    /// <summary>Connects the parts of the program, each of them has its own view model.</summary>
    public class MainViewModel
    {
        // Notes are the only thing that can be undone
        private class History : IEditHistory
        {
            public event Action? InputCompleting;

            int IEditHistory.Version => 0;
            event Action? IEditHistory.Committed { add { } remove { } }
            void IEditHistory.Commit() { }
            public void CompleteInput() => InputCompleting?.Invoke();
        }

        private static readonly Dictionary<Area, Func<DockLayout>> defaults = new()
        {
            [Area.Library] = () => new(new DockSplit(false, Fixed(290, PanelIds.Folders), new DockGroup(PanelIds.Files), Fixed(330, PanelIds.Selection, PanelIds.Metadata)), PanelIds.Files),
            [Area.Review] = () => new(new DockSplit(false,
                Fixed(270, PanelIds.FileList),
                new DockSplit(true, new DockSplit(false, new DockGroup(PanelIds.Viewer), Fixed(320, PanelIds.Notes)) { Size = DockSize.Share(1.3) }, new DockGroup(PanelIds.Timeline))), PanelIds.Timeline),
            [Area.Analysis] = () => new(new DockSplit(false, Fixed(320, PanelIds.Folder), new DockGroup(PanelIds.Queue)), PanelIds.Queue),
            [Area.Analyzers] = () => new(new DockSplit(false, Fixed(390, PanelIds.Analyzers), new DockGroup(PanelIds.Analyzer)), PanelIds.Analyzer),
        };
        private static DockGroup Fixed(double size, params string[] panels) => new(panels) { Size = new(size) };

        private readonly Settings settings;
        private readonly History history = new();
        private readonly DockLayout workspaces = new(new DockGroup(PanelIds.Workspaces));

        public LibraryViewModel Library { get; }
        public FilesViewModel Files { get; }
        public ProfilesViewModel Profiles { get; } = new();
        public VideosViewModel Videos { get; }
        public SoundsViewModel Sounds { get; }
        public NotesViewModel Notes { get; }
        public FileDetailsViewModel Details { get; }
        public SummariesViewModel Summaries { get; } = new();
        public QueueViewModel Queue { get; }
        public AnalyzersViewModel Analyzers { get; }
        public LayoutSet<Area> Layouts { get; } = new(defaults);

        public Area OpenArea { get; private set; } = Area.Library;
        public DockLayout Layout => OpenArea == Area.Workspaces ? workspaces : Layouts.Get(OpenArea);

        /// <summary>Another area is open, or its panels changed</summary>
        public event Action? PanelsChanged;

        /// <summary>What is typed in a text box shall be applied</summary>
        public event Action? InputCompleting { add => history.InputCompleting += value; remove => history.InputCompleting -= value; }

        public MainViewModel(Settings settings)
        {
            this.settings = settings;
            Library = new(settings);
            Files = new(Library);
            Videos = new(Files, Profiles, isLibrary: true);
            Sounds = new(Files);
            Notes = new(history, Files);
            Details = new(Library, Files);
            Queue = new(Library, Videos, Profiles);
            Analyzers = new(Profiles, Videos);
            Library.Connect(Notes);
            Library.FolderChanged += () => Profiles.Open(Library.Folder?.Path);
            Queue.Finished += Summaries.Reload;
            // A click on a note, the file shows the moment
            Notes.TimeRequested += time =>
            {
                Videos.GoTo((int)Math.Round(time.TotalSeconds * VideoViewModel.PositionsPerSecond));
                Sounds.GoTo((int)Math.Round(time.TotalSeconds * SoundViewModel.PositionsPerSecond));
            };

            try
            {
                Layouts.Set(Layouts.Load(settings.Layouts));
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException)
            {
                // The default ones are already there
            }
            Layouts.Edited += UpdatePanels;
            UpdatePanels();
        }

        public bool IsVisible(string panel) => Layout.VisiblePanels.Contains(panel);

        public void Open(Area area)
        {
            if (area == OpenArea) return;
            history.CompleteInput();
            OpenArea = area;
            UpdatePanels();
        }

        /// <summary>Shows a file where it can be watched and described.</summary>
        public void Review(SourceFile file)
        {
            Files.Open(file);
            Open(Area.Review);
        }

        public void ResetLayout(Area area)
        {
            Layouts.Reset(area);
            UpdatePanels();
        }

        private void UpdatePanels()
        {
            Details.SetVisible(IsVisible(PanelIds.Metadata));
            Analyzers.SetActive(IsVisible(PanelIds.Analyzer));
            // Nobody would know where it comes from
            if (!IsVisible(PanelIds.Viewer) && !IsVisible(PanelIds.Timeline))
            {
                Sounds.Stop();
                Videos.Stop();
            }
            PanelsChanged?.Invoke();
        }

        /// <summary>Reads the folders and everything about their files again.</summary>
        public async void Refresh()
        {
            // Not later, the user can type something else while the folders are read
            history.CompleteInput();
            Summaries.ReloadAll();
            Queue.AllowFailed();
            await Library.Refresh();
            Notes.Reload();
            Videos.Reload();
        }

        /// <returns>Why it is not possible, null without problems</returns>
        public string? SaveSettings()
        {
            return settings.SaveLayouts(Layouts.Save());
        }
    }
}
