using Skmr.Editor.Material.Files;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.ViewModels
{
    /// <summary>
    /// The files of a collection and of the opened folder, and which one of them is shown.
    /// What is known about a file belongs to the view model of its kind.
    /// </summary>
    public class FilesViewModel
    {
        /// <summary>Compares paths like the operating system</summary>
        public static StringComparer PathComparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        private readonly IFileCollection collection;
        private string? loadingFolder;
        private bool isReset;

        // Files that are linked in a script can be opened without being in the collection or the folder
        private bool isOpenedListed;

        /// <summary>Name of the collection</summary>
        public string CollectionName => collection.Name;

        /// <summary>The folder can be read without being a part of the collection</summary>
        public SourceFolder? Folder { get; private set; }

        /// <summary>Everything that belongs to the collection</summary>
        public IReadOnlyList<SourceFile> CollectionFiles { get; private set; } = [];

        /// <summary>null if there is nothing to show</summary>
        public SourceFile? Opened { get; private set; }

        /// <summary>Why a folder or a file can not be used</summary>
        public string? Error { get; private set; }

        public event Action? FolderChanged;

        /// <summary>Another collection was opened, its files follow with <see cref="ListChanged"/></summary>
        public event Action? CollectionOpened;

        /// <summary>Files were added to the collection or removed from it, or another one was opened</summary>
        public event Action? ListChanged;
        public event Action? OpenedChanged;
        public event Action? ErrorChanged;

        /// <summary>The shown file was chosen once more, it can have been changed by another program</summary>
        public event Action? OpenedAgain;

        public FilesViewModel(IFileCollection collection)
        {
            this.collection = collection;
            collection.Opened += () =>
            {
                Opened = null;
                isReset = true;
                SetError(null);
                CollectionOpened?.Invoke();
                if (collection.Folder is string folder && folder != Folder?.Path) _ = OpenFolder(folder);
            };
            collection.Changed += Update;
        }

        private void Update()
        {
            var old = CollectionFiles;
            CollectionFiles = collection.GetFiles(Opened);

            var oldOpened = Opened;
            if (Opened is null || isOpenedListed && !IsListed(Opened))
            {
                var index = Opened is null ? 0 : Math.Max(0, old.ToList().FindIndex(x => x.Path == Opened.Path));
                Opened = CollectionFiles.ElementAtOrDefault(Math.Min(index, CollectionFiles.Count - 1));
            }
            isOpenedListed = Opened is not null && IsListed(Opened);

            var isListChanged = isReset || !CollectionFiles.SequenceEqual(old);
            var isOpenedChanged = isReset || Opened != oldOpened;
            isReset = false;
            if (isListChanged) ListChanged?.Invoke();
            if (isOpenedChanged) OpenedChanged?.Invoke();
        }

        public bool IsInCollection(SourceFile file) => CollectionFiles.Any(x => PathComparer.Equals(x.Path, file.Path));

        private bool IsListed(SourceFile file) => IsInCollection(file) || Folder?.Contains(file.Path) == true;

        /// <summary>Shows a file, a script is read again if it is already shown. The collection is not changed by that.</summary>
        public void Open(SourceFile file)
        {
            SetError(null);
            if (file.Path == Opened?.Path)
            {
                OpenedAgain?.Invoke();
                return;
            }
            Opened = file;
            isOpenedListed = IsListed(file);
            OpenedChanged?.Invoke();
        }

        /// <summary>Adds files to the collection, folders are replaced by the files in them. The ones that are already there are only shown.</summary>
        public void Add(IEnumerable<string> paths)
        {
            var known = CollectionFiles.Select(x => x.Path).ToList();
            var added = new List<string>();
            string? last = null;
            string? error = null;
            foreach (var path in paths.SelectMany(x => Directory.Exists(x) ? GetFiles(x) : [x]))
            {
                if (FileKinds.Get(path) == FileKind.Other)
                {
                    error = $"{Path.GetFileName(path)} has a format that can not be used";
                    continue;
                }
                last = known.FirstOrDefault(x => PathComparer.Equals(x, path));
                if (last is not null) continue;
                known.Add(last = path);
                added.Add(path);
            }

            if (last is not null)
            {
                collection.Add(added);
                Open(CollectionFiles.First(x => x.Path == last));
            }
            SetError(error);
        }

        private static string[] GetFiles(string folder)
        {
            try
            {
                return Directory.GetFiles(folder).Where(x => FileKinds.Get(x) != FileKind.Other && !Path.GetFileName(x).StartsWith('.')).Order().ToArray();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        /// <summary>The file is not deleted.</summary>
        public void Remove(SourceFile file) => collection.Remove(file.Path);

        /// <summary>Also reads the folder again.</summary>
        public async Task OpenFolder(string path)
        {
            loadingFolder = path;
            SetError(null);
            SourceFolder? folder = null;
            string? error = null;
            try
            {
                folder = await Task.Run(() => new SourceFolder(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                error = e.Message;
            }
            // Another one was opened in the meantime
            if (loadingFolder != path) return;
            Folder = folder;
            SetError(error);
            FolderChanged?.Invoke();
            Update();
        }

        private void SetError(string? error)
        {
            if (error == Error) return;
            Error = error;
            ErrorChanged?.Invoke();
        }
    }
}
