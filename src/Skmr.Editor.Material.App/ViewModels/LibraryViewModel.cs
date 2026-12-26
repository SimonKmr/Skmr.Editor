using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.App.ViewModels
{
    /// <summary>A folder of the library, or one in it</summary>
    /// <param name="Depth">0 for the ones that the user added</param>
    /// <param name="Count">Files in it and in the folders below it</param>
    /// <param name="Error">Why it can not be read, null without problems</param>
    public record LibraryFolder(string Path, string Name, int Depth, int Count, string? Error = null)
    {
        public bool IsRoot => Depth == 0;
    }

    public enum FileOrder { Newest, Oldest, Name }

    /// <summary>The files of all folders that the user added, and which of them are shown. The files are never changed or moved.</summary>
    public class LibraryViewModel : IFileCollection
    {
        private readonly Settings settings;
        private readonly List<SourceFile> files = [];
        private readonly HashSet<string> analyzed = new(FilesViewModel.PathComparer);
        // While the folders are read, which can miss them
        private readonly List<string> analyzedMeanwhile = [];
        private readonly HashSet<string> tags = new(FileNotes.NameComparer);
        private NotesViewModel? notes;
        private int loads;

        /// <summary>Every folder with files, the ones in it follow behind it</summary>
        public IReadOnlyList<LibraryFolder> Folders { get; private set; } = [];

        /// <summary>null for the files of all folders</summary>
        public LibraryFolder? Folder { get; private set; }

        /// <summary>The ones that match all filters, in the chosen order</summary>
        public IReadOnlyList<SourceFile> Shown { get; private set; } = [];

        public int Count => files.Count;
        public bool IsLoading { get; private set; }

        /// <summary>Why something could not be added or saved, null without problems</summary>
        public string? Error { get; private set; }

        /// <summary><see cref="Folders"/>, <see cref="Error"/> or <see cref="IsLoading"/> changed</summary>
        public event Action? FoldersChanged;

        /// <summary>Another folder was chosen, or the same one was read again</summary>
        public event Action? FolderChanged;

        /// <summary><see cref="Shown"/> or one of the filters changed</summary>
        public event Action? ShownChanged;

        /// <summary>A video was analyzed</summary>
        public event Action? AnalyzedChanged;

        public LibraryViewModel(Settings settings) => this.settings = settings;

        /// <summary>The filters use the notes, which need the files themselves.</summary>
        public void Connect(NotesViewModel notes)
        {
            this.notes = notes;
            notes.Changed += UpdateShown;
        }

        #region Folders

        /// <summary>Reads all folders again, other programs can have changed them.</summary>
        public Task Refresh() => Refresh(null);

        private async Task Refresh(string? error)
        {
            var load = ++loads;
            if (!IsLoading) analyzedMeanwhile.Clear();
            IsLoading = true;
            Error = error ?? settings.ReadFolders();
            FoldersChanged?.Invoke();
            var roots = settings.Folders.ToArray();
            var loaded = await Task.Run(() => roots.Select(Read).ToArray());
            // Another one was added in the meantime
            if (load != loads) return;

            IsLoading = false;
            files.Clear();
            analyzed.Clear();
            foreach (var root in loaded)
            {
                files.AddRange(root.Files);
                analyzed.UnionWith(root.Analyses);
            }
            analyzed.UnionWith(analyzedMeanwhile);
            Folders = [.. loaded.SelectMany(x => x.Folders)];
            Folder = Folders.FirstOrDefault(x => x.Path == Folder?.Path);
            FoldersChanged?.Invoke();
            FolderChanged?.Invoke();
            Changed?.Invoke();
            UpdateShown();
        }

        private static (IReadOnlyList<SourceFile> Files, IReadOnlyList<string> Analyses, IReadOnlyList<LibraryFolder> Folders) Read(string root)
        {
            try
            {
                if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The folder was not found. Maybe its drive is not connected");
                var source = new SourceFolder(root);
                var files = source.Files.Where(x => x.Kind is FileKind.Video or FileKind.Audio or FileKind.Picture).ToArray();
                return (files, source.Analyses, GetFolders(source.Path, files));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return ([], [], [new LibraryFolder(root, GetName(root), 0, 0, e.Message)]);
            }
        }

        private static List<LibraryFolder> GetFolders(string root, IReadOnlyList<SourceFile> files)
        {
            // Empty text for the root itself
            var counts = new Dictionary<string, int> { [""] = 0 };
            foreach (var file in files)
            {
                for (var folder = file.Folder; ; folder = folder.LastIndexOf('/') is >= 0 and var end ? folder[..end] : "")
                {
                    counts[folder] = counts.GetValueOrDefault(folder) + 1;
                    if (folder == "") break;
                }
            }
            var children = counts.Keys.Where(x => x != "").ToLookup(x => x.LastIndexOf('/') is >= 0 and var end ? x[..end] : "");
            var result = new List<LibraryFolder>();
            void Add(string folder, int depth)
            {
                var path = folder == "" ? root : Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar));
                result.Add(new(path, GetName(path), depth, counts[folder]));
                foreach (var child in children[folder].OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)) Add(child, depth + 1);
            }
            Add("", 0);
            return result;
        }

        private static string GetName(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

        /// <summary>The folders in it belong to the library as well.</summary>
        public Task AddFolder(string path)
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var isKnown = false;
            var error = settings.ChangeFolders(folders =>
            {
                isKnown = folders.Any(x => FilesViewModel.PathComparer.Equals(x, path) || IsInside(path, x));
                if (isKnown) return;
                // Otherwise their files would be there twice
                folders.RemoveAll(x => IsInside(x, path));
                folders.Add(path);
            });
            return Refresh(isKnown ? $"{GetName(path)} already belongs to the library" : error);
        }

        /// <summary>Nothing is deleted.</summary>
        public Task RemoveFolder(LibraryFolder folder)
        {
            return Refresh(settings.ChangeFolders(folders => folders.RemoveAll(x => FilesViewModel.PathComparer.Equals(x, folder.Path))));
        }

        private static bool IsInside(string path, string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || Path.EndsInDirectorySeparator(folder) && path.StartsWith(folder, StringComparison.Ordinal);

        /// <param name="folder">null for all of them</param>
        public void Choose(LibraryFolder? folder)
        {
            if (folder?.Path == Folder?.Path) return;
            Folder = folder;
            FolderChanged?.Invoke();
            UpdateShown();
        }

        /// <param name="folder">null for all files</param>
        public IEnumerable<SourceFile> GetFiles(LibraryFolder? folder) => folder is null ? files : files.Where(x => IsInside(x.Path, folder.Path));

        #endregion

        #region Filters

        /// <summary>null for every kind</summary>
        public FileKind? Kind { get; private set; }
        public FileOrder Order { get; private set; }
        public string Search { get; private set; } = "";
        public bool ShowsNotAnalyzed { get; private set; }
        public bool ShowsAnalyzed { get; private set; }
        public bool ShowsWithNotes { get; private set; }

        /// <summary>Something is hidden because of the filters</summary>
        public bool IsFiltering => Kind is not null || Search != "" || tags.Count > 0 || ShowsNotAnalyzed || ShowsAnalyzed || ShowsWithNotes;

        /// <summary>The tags of the files in the folder, the most frequent ones first. The chosen ones are always in it</summary>
        public IReadOnlyList<string> Tags { get; private set; } = [];

        public bool IsChosen(string tag) => tags.Contains(tag);

        public void SetKind(FileKind? kind) => Set(() => Kind = kind);
        public void SetOrder(FileOrder order) => Set(() => Order = order);
        public void SetSearch(string text) => Set(() => Search = text.Trim());
        public void SetNotAnalyzed(bool isShown) => Set(() => ShowsNotAnalyzed = isShown);
        public void SetAnalyzed(bool isShown) => Set(() => ShowsAnalyzed = isShown);
        public void SetWithNotes(bool isShown) => Set(() => ShowsWithNotes = isShown);

        /// <summary>A file needs all chosen tags to be shown.</summary>
        public void ToggleTag(string tag) => Set(() =>
        {
            if (!tags.Remove(tag)) tags.Add(tag);
        });

        private void Set(Action change)
        {
            change();
            UpdateShown();
        }

        public bool IsAnalyzed(SourceFile file) => analyzed.Contains(file.Path);

        public void MarkAnalyzed(string path)
        {
            if (IsLoading) analyzedMeanwhile.Add(path);
            if (!analyzed.Add(path)) return;
            AnalyzedChanged?.Invoke();
            UpdateShown();
        }

        private FileNotes GetNotes(SourceFile file) => notes?.Get(file.Path) ?? FileNotes.Empty;

        /// <summary>In the chosen folder, for the filters</summary>
        public (int NotAnalyzed, int Analyzed, int WithNotes) Counts { get; private set; }

        private void UpdateShown()
        {
            var all = GetFiles(Folder).ToArray();
            Tags = [.. (notes?.GetTags(all.Select(x => x.Path)) ?? []).Union(tags, FileNotes.NameComparer)];
            var videos = all.Count(x => x.Kind == FileKind.Video);
            var done = all.Count(x => x.Kind == FileKind.Video && IsAnalyzed(x));
            Counts = (videos - done, done, all.Count(x => !GetNotes(x).IsEmpty));

            var found = all.Where(IsShown);
            Shown = Order switch
            {
                FileOrder.Newest => [.. found.OrderByDescending(x => x.Date).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)],
                FileOrder.Oldest => [.. found.OrderBy(x => x.Date).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)],
                _ => [.. found.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Path, StringComparer.Ordinal)],
            };
            ShownChanged?.Invoke();
        }

        private bool IsShown(SourceFile file)
        {
            if (Kind is not null && file.Kind != Kind) return false;
            if ((ShowsAnalyzed || ShowsNotAnalyzed) && (file.Kind != FileKind.Video || !(IsAnalyzed(file) ? ShowsAnalyzed : ShowsNotAnalyzed))) return false;
            var notes = GetNotes(file);
            if (ShowsWithNotes && notes.IsEmpty) return false;
            if (!tags.All(x => notes.Tags.Contains(x, FileNotes.NameComparer))) return false;
            return Search == "" || new[] { file.Name }.Concat(notes.Tags).Concat(notes.Times.SelectMany(x => new[] { x.Name, x.Text })).Any(x => x.Contains(Search, StringComparison.CurrentCultureIgnoreCase));
        }

        #endregion

        #region IFileCollection

        string IFileCollection.Name => "Library";

        // All folders are always read
        string? IFileCollection.Folder => null;
        event Action? IFileCollection.Opened { add { } remove { } }
        event Action? IFileCollection.ContentChanged { add { } remove { } }

        /// <summary>The files of the library changed, for the parts that only need the collection</summary>
        public event Action? Changed;

        // The first one is opened when the program starts, it should be the first one that is shown
        IReadOnlyList<SourceFile> IFileCollection.GetFiles(SourceFile? opened) => [.. files.OrderByDescending(x => x.Date).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)];

        // The folders decide which files there are
        void IFileCollection.Add(IReadOnlyList<string> paths) { }
        void IFileCollection.Remove(string path) { }
        IReadOnlyList<DetailSection> IFileCollection.GetContentDetails() => [];

        #endregion
    }
}
