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
            var script = Preview;
            Preview = null;
            Use(script, previewText);
            files.Open(FilesViewModel.ProjectScript);
        }

        /// <summary>All scripts that can be chosen: the files of the project, then the ones of the opened folder</summary>
        public IReadOnlyList<SourceFile> GetScripts() => [.. files.ProjectFiles.Concat(files.Folder?.Files ?? [])
            .Where(x => x.Kind == FileKind.Script && x != FilesViewModel.ProjectScript).DistinctBy(x => x.Path, FilesViewModel.PathComparer)];

        /// <summary>Whether the script of the project would be lost if another one is used</summary>
        public bool HasOwnScript => !string.IsNullOrWhiteSpace(Project.Script) && (Project.ScriptPath is null || Project.IsScriptEdited);

        /// <summary>Replaces the script of the project with a file, as a single step.</summary>
        /// <param name="canUse">Asked again after the file was read, which can take a while</param>
        /// <returns>Why the file can not be read, null without problems</returns>
        public async Task<string?> Use(SourceFile script, Func<bool> canUse)
        {
            var project = Project;
            string text;
            try
            {
                text = await File.ReadAllTextAsync(script.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
            // Another project was opened in the meantime
            if (Project == project && canUse()) Use(script, text.Replace("\r\n", "\n").Replace('\r', '\n'));
            return null;
        }

        private void Use(SourceFile script, string text)
        {
            document.Commit();
            var isOpened = files.Folder?.Contains(script.Path) == true;
            // Files that were found before are still valid if the folder of the script is not opened
            var isSame = Project.ScriptPath is not null && FilesViewModel.PathComparer.Equals(script.Path, Project.ScriptPath);
            string? Find(string link)
            {
                var old = isSame ? Project.ScriptFiles.GetValueOrDefault(link) : null;
                return isOpened ? FindFile(script, link) ?? old : old ?? FindFile(script, link);
            }
            var links = GetLinks(text).Select(x => (Link: x, Path: Find(x))).ToArray();

            Project.Script = text;
            Project.ScriptPath = script.Path;
            Project.MarkScriptAsImported();
            Project.ScriptFolder = isOpened ? files.Folder!.Path : isSame ? Project.ScriptFolder : null;
            Project.ScriptFiles.Clear();
            foreach (var (link, path) in links)
            {
                if (path is not null) Project.ScriptFiles[link] = path;
            }
            Complete();
        }

        private string? FindFile(SourceFile? script, string link)
        {
            // Relative to the script, which also works without an opened folder
            if (script is not null && !Path.IsPathRooted(link) && !link.Contains("://"))
            {
                var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(script.Path)!, link));
                if (FileKinds.Get(path) != FileKind.Other && File.Exists(path)) return path;
            }
            return files.Folder?.Find(link, script?.Folder ?? "")?.Path;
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
            Items = CreateItems(Preview, Preview is null ? Project.Script : previewText);
            if (Selected is not null && !Items.Contains(Selected)) Selected = null;
            ItemsChanged?.Invoke();
            SelectionChanged?.Invoke();
        }

        /// <param name="script">null for the one of the project</param>
        private List<ScriptItem> CreateItems(SourceFile? script, string text)
        {
            var items = new List<ScriptItem>();
            var passages = 0;
            foreach (var block in ScriptAnalyzer.Analyze(text))
            {
                ScriptItem? item = block switch
                {
                    ScriptHeading heading => new HeadingItem(heading.Text, heading.Level),
                    ScriptPassage passage => new PassageItem(passage.Text, ++passages),
                    ScriptFile file => CreateFile(script, file.Link),
                    _ => null,
                };
                if (item is not null) items.Add(item);
            }
            return items;
        }

        private ScriptItem? CreateFile(SourceFile? script, string link)
        {
            var path = script is null ? Project.ScriptFiles.GetValueOrDefault(link) : null;
            // Links can also be added while the text is edited
            path ??= FindFile(script, link);
            // Other notes can be embedded like files
            if (path is null) return Path.GetExtension(link).ToLowerInvariant() is "" or ".md" ? null : new MissingItem(link);
            return FileKinds.Get(path) switch
            {
                FileKind.Picture => new PictureItem(path),
                FileKind.Script => null,
                var kind => new FileItem(path, kind),
            };
        }

        /// <summary>The blocks of the script of the project, also while another one is shown</summary>
        public IReadOnlyList<ScriptItem> GetProjectItems() => CreateItems(null, Project.Script);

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

        /// <returns>The first block of the project that uses the template, null if there is none</returns>
        public TemplateContent? FindContent(Composition template)
            => CreateItems(null, Project.Script).OfType<GraphicItem>().FirstOrDefault(x => GetTemplate(x) == template)?.CreateContent();

        /// <summary>All blocks of the script of the project that become a graphic</summary>
        public IEnumerable<(Composition Template, TemplateContent Content)> GetGraphics()
            => from item in CreateItems(null, Project.Script).OfType<GraphicItem>() let template = GetTemplate(item) where template is not null select (template, item.CreateContent());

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
            var name = Project.GetFreeName(item.Name);
            var copy = Project.LoadComposition(Project.SaveComposition(template), name);
            Project.Templates.Add(copy);
            SetTemplate(item, name);
            return copy;
        }

        #endregion
    }
}
