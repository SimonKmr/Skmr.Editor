using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// The files of the project and of the opened folder, and which one of them is shown.
    /// What is known about a file belongs to the view model of its kind.
    /// </summary>
    public class FilesViewModel
    {
        /// <summary>Compares paths like the operating system</summary>
        public static StringComparer PathComparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        /// <summary>The script of the project is saved in the project, it can be opened like a file</summary>
        public static SourceFile ProjectScript { get; } = new("", "", FileKind.Script);

        private readonly DocumentViewModel document;
        private string? loadingFolder;
        private Workspace workspace;
        private bool isReset;

        // Files that are linked in a script can be opened without being in the project or the folder
        private bool isOpenedListed;

        private Project Project => document.Project;

        /// <summary>The folder can be read without being a part of the project</summary>
        public SourceFolder? Folder { get; private set; }

        /// <summary>Everything that belongs to the project, begins with its script if there is one</summary>
        public IReadOnlyList<SourceFile> ProjectFiles { get; private set; } = [];

        /// <summary>null if there is nothing to show</summary>
        public SourceFile? Opened { get; private set; }

        /// <summary>Why a folder or a file can not be used</summary>
        public string? Error { get; private set; }

        public event Action? FolderChanged;

        /// <summary>Files were added to the project or removed from it</summary>
        public event Action? ListChanged;
        public event Action? OpenedChanged;
        public event Action? ErrorChanged;

        /// <summary>The shown file was chosen once more, it can have been changed by another program</summary>
        public event Action? OpenedAgain;

        public FilesViewModel(DocumentViewModel document)
        {
            this.document = document;
            document.Opened += () =>
            {
                Opened = null;
                isReset = true;
                SetError(null);
                if (Project.ScriptFolder is string folder && folder != Folder?.Path) _ = OpenFolder(folder);
            };
            document.Changed += change =>
            {
                if (change.HasFlag(Change.Structure)) Update();
            };
        }

        // Also after undo or when another project was opened
        private void Update()
        {
            // An empty script stays while it is opened, because it is probably being written
            var hasScript = Project.Workspace == Workspace.VideoEssay || Project.Script != "" || Opened == ProjectScript && Project.Workspace == workspace;
            workspace = Project.Workspace;
            var old = ProjectFiles;
            // Older projects contain videos with any extension, their page shows whether they can be used
            var files = Project.Files.Select(x => new SourceFile(x, "", FileKinds.Get(x) is var kind and not FileKind.Other ? kind : FileKind.Video));
            ProjectFiles = (hasScript ? files.Prepend(ProjectScript) : files).ToArray();

            var oldOpened = Opened;
            if (Opened is null || isOpenedListed && !IsListed(Opened))
            {
                var index = Opened is null ? 0 : Math.Max(0, old.ToList().FindIndex(x => x.Path == Opened.Path));
                Opened = ProjectFiles.ElementAtOrDefault(Math.Min(index, ProjectFiles.Count - 1));
            }
            isOpenedListed = Opened is not null && IsListed(Opened);

            var isOpenedChanged = isReset || Opened != oldOpened;
            isReset = false;
            if (!ProjectFiles.SequenceEqual(old)) ListChanged?.Invoke();
            if (isOpenedChanged) OpenedChanged?.Invoke();
        }

        public bool IsInProject(SourceFile file) => ProjectFiles.Any(x => PathComparer.Equals(x.Path, file.Path));

        private bool IsListed(SourceFile file) => IsInProject(file) || Folder?.Contains(file.Path) == true;

        /// <summary>Shows a file, a script is read again if it is already shown. The project is not changed by that.</summary>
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

        /// <summary>Adds files to the project, folders are replaced by the files in them. The ones that are already there are only shown.</summary>
        public void Add(IEnumerable<string> paths)
        {
            string? last = null;
            string? error = null;
            foreach (var path in paths.SelectMany(x => Directory.Exists(x) ? GetFiles(x) : [x]))
            {
                if (FileKinds.Get(path) == FileKind.Other)
                {
                    error = $"{Path.GetFileName(path)} has a format that can not be used";
                    continue;
                }
                last = Project.Files.FirstOrDefault(x => PathComparer.Equals(x, path));
                if (last is null) Project.Files.Add(last = path);
            }

            if (last is not null)
            {
                document.Commit();
                document.Notify(Change.Structure);
                Open(ProjectFiles.First(x => x.Path == last));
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
        public void Remove(SourceFile file)
        {
            if (Project.Files.RemoveAll(x => PathComparer.Equals(x, file.Path)) == 0) return;
            document.Commit();
            document.Notify(Change.Structure);
        }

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
