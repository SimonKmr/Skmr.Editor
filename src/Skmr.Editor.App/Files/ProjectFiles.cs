using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Files
{
    /// <summary>The files of the project, begins with its script if there is one</summary>
    public class ProjectFiles : IFileCollection
    {
        /// <summary>It is saved in the project, and can be opened like a file</summary>
        public static SourceFile Script { get; } = new("", "", FileKind.Script) { Name = "Script" };

        private readonly DocumentViewModel document;
        private Workspace workspace;

        private Project Project => document.Project;

        public string Name => "Project";
        public string? Folder => Project.ScriptFolder;

        public event Action? Opened;
        public event Action? Changed;
        public event Action? ContentChanged;

        public ProjectFiles(DocumentViewModel document)
        {
            this.document = document;
            document.Opened += () => Opened?.Invoke();
            // Also after undo or when another project was opened
            document.Changed += change =>
            {
                if (change.HasFlag(Change.Structure)) Changed?.Invoke();
                ContentChanged?.Invoke();
            };
        }

        public IReadOnlyList<SourceFile> GetFiles(SourceFile? opened)
        {
            // An empty script stays while it is opened, because it is probably being written
            var hasScript = Project.Workspace == Workspace.VideoEssay || Project.Script != "" || opened == Script && Project.Workspace == workspace;
            workspace = Project.Workspace;
            // Older projects contain videos with any extension, their page shows whether they can be used
            var files = Project.Files.Select(x => new SourceFile(x, "", FileKinds.Get(x) is var kind and not FileKind.Other ? kind : FileKind.Video));
            return (hasScript ? files.Prepend(Script) : files).ToArray();
        }

        public void Add(IReadOnlyList<string> paths)
        {
            Project.Files.AddRange(paths);
            Complete();
        }

        public void Remove(string path)
        {
            if (Project.Files.RemoveAll(x => FilesViewModel.PathComparer.Equals(x, path)) > 0) Complete();
        }

        private void Complete()
        {
            document.Commit();
            document.Notify(Change.Structure);
        }

        public IReadOnlyList<DetailSection> GetContentDetails() => FileDetails.ReadScript(Project.Script);
    }
}
