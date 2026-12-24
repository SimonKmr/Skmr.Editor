using Skmr.Editor.Analyzer.Text;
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
    /// The blocks of the opened script, which become motion graphics. When they are shown is not decided here.
    /// </summary>
    public class ScriptBlocksViewModel
    {
        private readonly DocumentViewModel document;
        private readonly FilesViewModel files;

        /// <summary>Why the file can not be read</summary>
        public string? Error { get; private set; }

        /// <summary>A script that is not used by the project, null when the one of the project is shown</summary>
        public SourceFile? Preview { get; private set; }

        public IReadOnlyList<ScriptItem> Items { get; private set; } = [];
        public ScriptItem? Selected { get; private set; }

        private string previewText = "";
        private Project Project => document.Project;

        /// <summary>Another script or other blocks are shown</summary>
        public event Action? ItemsChanged;
        public event Action? SelectionChanged;

        public ScriptBlocksViewModel(DocumentViewModel document, FilesViewModel files)
        {
            this.document = document;
            this.files = files;
            document.Opened += () => (Preview, Selected, Error) = (null, null, null);
            files.OpenedChanged += () =>
            {
                Selected = null;
                _ = Load();
            };
            // The text can have changed as well
            files.FolderChanged += () => _ = Load();
            files.OpenedAgain += () => _ = Load();
        }

        private async Task Load()
        {
            if (files.Opened is not { Kind: FileKind.Script } file) return;
            string? error = null;
            var text = "";
            if (file != FilesViewModel.ProjectScript)
            {
                try
                {
                    text = await File.ReadAllTextAsync(file.Path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    error = e.Message;
                }
                // Another one was opened in the meantime
                if (files.Opened != file) return;
            }
            Preview = file == FilesViewModel.ProjectScript ? null : file;
            previewText = text.Replace("\r\n", "\n").Replace('\r', '\n');
            Error = error;
            Refresh();
        }

        /// <summary>Replaces the script of the project with the shown one, as a single step.</summary>
        public void UsePreview()
        {
            if (Preview is null || Error is not null) return;
            document.Commit();
            var links = GetLinks(previewText).Select(x => (Link: x, Path: FindFile(x))).ToArray();

            Project.Script = previewText;
            Project.ScriptFolder = files.Folder?.Contains(Preview.Path) == true ? files.Folder.Path : null;
            Project.ScriptFiles.Clear();
            foreach (var (link, path) in links)
            {
                if (path is not null) Project.ScriptFiles[link] = path;
            }
            Preview = null;
            Complete();
            files.Open(FilesViewModel.ProjectScript);
        }

        private string? FindFile(string link)
        {
            // Relative to the script, which also works without an opened folder
            if (Preview is not null && !Path.IsPathRooted(link) && !link.Contains("://"))
            {
                var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Preview.Path)!, link));
                if (FileKinds.Get(path) != FileKind.Other && File.Exists(path)) return path;
            }
            return files.Folder?.Find(link, Preview?.Folder ?? "")?.Path;
        }

        private static IEnumerable<string> GetLinks(string text) => ScriptAnalyzer.Analyze(text).OfType<ScriptFile>().Select(x => x.Link).Distinct();

        private void Complete()
        {
            document.Commit();
            document.Notify(Change.Structure);
            Refresh();
        }

        /// <summary>Analyzes the shown script again.</summary>
        public void Refresh()
        {
            var items = new List<ScriptItem>();
            var passages = 0;
            foreach (var block in ScriptAnalyzer.Analyze(Preview is null ? Project.Script : previewText))
            {
                ScriptItem? item = block switch
                {
                    ScriptHeading heading => new HeadingItem(heading.Text, heading.Level),
                    ScriptPassage passage => new PassageItem(passage.Text, ++passages),
                    ScriptFile file => CreateFile(file.Link),
                    _ => null,
                };
                if (item is not null) items.Add(item);
            }
            Items = items;

            if (Selected is not null && !items.Contains(Selected)) Selected = null;
            ItemsChanged?.Invoke();
            SelectionChanged?.Invoke();
        }

        private ScriptItem? CreateFile(string link)
        {
            var path = Preview is null ? Project.ScriptFiles.GetValueOrDefault(link) : null;
            // Links can also be added while the text is edited
            path ??= FindFile(link);
            // Other notes can be embedded like files
            if (path is null) return Path.GetExtension(link).ToLowerInvariant() is "" or ".md" ? null : new MissingItem(link);
            return FileKinds.Get(path) switch
            {
                FileKind.Picture => new PictureItem(path),
                FileKind.Script => null,
                var kind => new FileItem(path, kind),
            };
        }

        public void Select(ScriptItem? item)
        {
            Selected = item;
            SelectionChanged?.Invoke();
        }

        #region Templates

        /// <summary>The choice is a part of the project, therefore the script has to be used first</summary>
        public bool CanChooseTemplate(GraphicItem item) => Preview is null && Items.Contains(item);

        /// <returns>Name of the template for a kind of block, empty for none</returns>
        public string GetBlockTemplate(string block) => Project.BlockTemplates.GetValueOrDefault(block) ?? BlockKinds.GetDefaultTemplate(block);

        public void SetBlockTemplate(string block, string template)
        {
            Project.BlockTemplates[block] = template;
            Complete();
        }

        public bool HasOwnTemplate(GraphicItem item) => Project.ItemTemplates.ContainsKey(item.Key);

        /// <returns>null if the block does not become a graphic</returns>
        public Composition? GetTemplate(GraphicItem item)
            => Project.FindTemplate(Project.ItemTemplates.GetValueOrDefault(item.Key) ?? GetBlockTemplate(item.Block));

        /// <param name="template">null for the one of its kind</param>
        public void SetTemplate(GraphicItem item, string? template)
        {
            if (template is null) Project.ItemTemplates.Remove(item.Key);
            else Project.ItemTemplates[item.Key] = template;
            Complete();
        }

        /// <summary>Gives the block a copy of its template, which can be changed without changing the other blocks.</summary>
        public Composition? CreateOwnTemplate(GraphicItem item)
        {
            if (GetTemplate(item) is not Composition template) return null;
            var name = item.Name;
            for (int i = 2; Project.FindTemplate(name) is not null; i++) name = $"{item.Name} {i}";

            var copy = Project.LoadComposition(Project.SaveComposition(template), name);
            Project.Templates.Add(copy);
            SetTemplate(item, name);
            return copy;
        }

        #endregion
    }
}
