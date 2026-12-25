using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Skmr.Editor.App.Files;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Explorer;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.UI.Components.Explorer;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Views.Files
{
    /// <summary>The files of the project, and below them the ones of the opened folder</summary>
    internal class FileExplorer : IExplorer
    {
        private readonly FilesViewModel vm;
        private readonly VideosViewModel videos;
        private readonly NotesViewModel notes;
        private readonly ProjectSection project;
        private FolderSection? folder;

        public string? Title => null;
        public IReadOnlyList<ExplorerCategory> Categories { get; } = [ExplorerCategories.Videos, ExplorerCategories.Audio, ExplorerCategories.Pictures, ExplorerCategories.Scripts];
        public IReadOnlyList<IExplorerSection> Sections => folder is null ? [project] : [project, folder];
        public IReadOnlyList<ExplorerCommand> Commands { get; }
        public string? Hint => vm.ProjectFiles.Count > 0 || folder is not null ? null : "Drop videos, sounds, pictures or scripts here, or open a folder, for example your vault of Obsidian.";
        public string? Error => vm.Error;

        public IReadOnlyList<string> Tags { get; private set; } = [];

        public event Action? Changed;
        public event Action? TagsChanged;
        public event Action? DetailsChanged;
        public event Action? SelectionChanged;

        /// <param name="owner">Belongs to the window that shows the dialogs</param>
        public FileExplorer(FilesViewModel vm, VideosViewModel videos, NotesViewModel notes, Control owner)
        {
            this.vm = vm;
            this.videos = videos;
            this.notes = notes;
            project = new(this);
            Commands =
            [
                new("Add files…", "Videos, sounds, pictures and scripts. You can also drop them here from the file explorer", () => SelectFiles(owner)),
                new("Open folder…", "Shows a folder without adding it, for example the one with your scripts", () => SelectFolder(owner)),
            ];
            UpdateFolder();
            vm.ListChanged += () =>
            {
                project.Update();
                Changed?.Invoke();
                UpdateTags();
            };
            vm.FolderChanged += () =>
            {
                UpdateFolder();
                Changed?.Invoke();
                UpdateTags();
            };
            vm.ErrorChanged += () => Changed?.Invoke();
            vm.OpenedChanged += () => SelectionChanged?.Invoke();
            videos.VideoChanged += _ => DetailsChanged?.Invoke();
            notes.Changed += () =>
            {
                UpdateTags();
                DetailsChanged?.Invoke();
            };
        }

        private void UpdateTags()
        {
            Tags = [.. vm.ProjectFiles.Concat(vm.Folder?.Files ?? []).Select(x => x.Path).Distinct(FilesViewModel.PathComparer).SelectMany(x => notes.Get(x).Tags)
                .GroupBy(x => x, FileNotes.NameComparer).OrderByDescending(x => x.Count()).ThenBy(x => x.Key, FileNotes.NameComparer).Select(x => x.Key)];
            TagsChanged?.Invoke();
        }

        private void UpdateFolder() => folder = vm.Folder is null ? null : new(this, vm.Folder);

        // The same file can be in the project and in the folder
        public bool IsSelected(IExplorerItem item) => item is FileItem { File: var file } && file.Path == vm.Opened?.Path;

        public void Select(IExplorerItem item) => vm.Open(((FileItem)item).File);

        // It can have been changed by another program
        public void SelectAgain(IExplorerItem item)
        {
            if (((FileItem)item).File is { Kind: FileKind.Script } file) vm.Open(file);
        }

        private async void SelectFiles(Control owner)
        {
            var files = await TopLevel.GetTopLevel(owner)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add files",
                AllowMultiple = true,
                FileTypeFilter = [FileTypes.All],
            });
            vm.Add(files.Select(x => x.TryGetLocalPath()).OfType<string>());
        }

        private async void SelectFolder(Control owner)
        {
            var folders = await TopLevel.GetTopLevel(owner)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open folder" });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is string path) await vm.OpenFolder(path);
        }

        private class ProjectSection : IExplorerSection
        {
            private readonly FileExplorer explorer;
            public string Name => "Project";
            public IReadOnlyList<IExplorerItem> Items { get; private set; } = [];

            public ProjectSection(FileExplorer explorer)
            {
                this.explorer = explorer;
                Update();
            }

            public void Update() => Items = [.. explorer.vm.ProjectFiles.Select(x => new FileItem(x, IsInProject: true, explorer.vm, explorer.videos, explorer.notes))];
        }

        private class FolderSection : IExplorerSection
        {
            public string Name { get; }
            public string? ToolTip { get; }
            public IReadOnlyList<IExplorerItem> Items { get; }
            public ExplorerCommand? Command { get; }
            public bool IsVisibleWhenEmpty => true;

            public FolderSection(FileExplorer explorer, SourceFolder source)
            {
                var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(source.Path));
                // Drives do not have a name
                Name = name == "" ? source.Path : name;
                ToolTip = source.Path;
                Command = new("↻", "Read the folder again", () => _ = explorer.vm.OpenFolder(source.Path));

                var folders = new Dictionary<string, List<IExplorerItem>> { [""] = [] };
                List<IExplorerItem> GetChildren(string path)
                {
                    if (folders.TryGetValue(path, out var children)) return children;
                    var end = path.LastIndexOf('/');
                    folders.Add(path, children = []);
                    GetChildren(end < 0 ? "" : path[..end]).Add(new FolderItem(path[(end + 1)..], children));
                    return children;
                }
                foreach (var file in source.Files) GetChildren(file.Folder).Add(new FileItem(file, IsInProject: false, explorer.vm, explorer.videos, explorer.notes));
                foreach (var children in folders.Values)
                {
                    var sorted = children.OrderBy(x => x is FileItem).ThenBy(x => (x as FileItem)?.File.Kind).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                    children.Clear();
                    children.AddRange(sorted);
                }
                Items = folders[""];
            }
        }

        private class FolderItem(string name, IReadOnlyList<IExplorerItem> items) : IExplorerItem
        {
            public string Name => name;
            public ExplorerCategory? Category => null;
            public IReadOnlyList<IExplorerItem> Items => items;
        }

        private record FileItem(SourceFile File, bool IsInProject, FilesViewModel Files, VideosViewModel Videos, NotesViewModel Notes) : IExplorerItem
        {
            public string Name => File == FilesViewModel.ProjectScript ? "Script" : File.Name;
            public ExplorerCategory? Category => ExplorerCategories.Get(File.Kind);

            public IReadOnlyList<string> Tags => Notes.Get(File.Path).Tags;

            // The videos of a folder are not loaded
            public bool HasPicture => IsInProject && File.Kind == FileKind.Video;

            public IReadOnlyList<ExplorerCommand> Commands => File == FilesViewModel.ProjectScript ? []
                : IsInProject ? [new("Remove from project", null, () => Files.Remove(File))] : [new("Add to project", null, () => Files.Add([File.Path]))];

            public ExplorerDetails GetDetails()
            {
                if (File == FilesViewModel.ProjectScript) return new();
                var tags = string.Join(", ", Tags);
                var toolTip = tags == "" ? File.Path : $"{File.Path}\nTags: {tags}";
                if (!HasPicture || Videos.Find(File.Path) is not { } video) return new(ToolTip: toolTip);
                var problem = video.Error ?? video.AnalysisError;
                return new(
                    video.Thumbnail,
                    State: video.Error ?? (video.Info is null ? "Loading" : VideoTexts.GetState(video)) + (tags == "" ? "" : ", " + tags),
                    Progress: video.State == AnalysisState.Running ? video.Progress : null,
                    HasProblem: problem is not null,
                    // Only the beginning is visible in the narrow list
                    ToolTip: problem is null ? toolTip : $"{toolTip}\n{problem}");
            }
        }
    }
}
