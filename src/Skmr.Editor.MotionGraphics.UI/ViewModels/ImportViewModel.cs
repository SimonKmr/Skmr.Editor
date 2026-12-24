using Skmr.Editor.Analyzer.Text;
using Skmr.Editor.MotionGraphics.UI.Import;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// Collects what belongs to the video: a script is chosen from a folder, and its blocks become motion graphics.
    /// When they are shown is not decided here.
    /// </summary>
    public class ImportViewModel
    {
        private readonly DocumentViewModel document;
        private string? loadingFolder;

        public SourceFolder? Folder { get; private set; }

        /// <summary>Why a folder or a file can not be read</summary>
        public string? Error { get; private set; }

        /// <summary>A script of the folder that is not used by the project, null when the one of the project is shown</summary>
        public SourceFile? Preview { get; private set; }

        public IReadOnlyList<ImportItem> Items { get; private set; } = [];
        public ImportItem? Selected { get; private set; }

        private string previewText = "";
        private Project Project => document.Project;

        public event Action? FolderChanged;

        /// <summary>Another script or other blocks are shown</summary>
        public event Action? ItemsChanged;
        public event Action? SelectionChanged;

        public ImportViewModel(DocumentViewModel document)
        {
            this.document = document;
            document.Opened += () =>
            {
                Preview = null;
                Selected = null;
                Error = null;
                if (Project.ScriptFolder is string folder && folder != Folder?.Path) _ = OpenFolder(folder);
            };
        }

        /// <summary>Also reads the folder again.</summary>
        public async Task OpenFolder(string path)
        {
            loadingFolder = path;
            Error = null;
            SourceFolder? folder = null;
            try
            {
                folder = await Task.Run(() => new SourceFolder(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (loadingFolder == path) Error = e.Message;
            }
            // Another one was opened in the meantime
            if (loadingFolder != path) return;
            Folder = folder;
            FolderChanged?.Invoke();
            Refresh();
        }

        /// <summary>Shows a file of the folder without changing the project.</summary>
        public async Task Open(SourceFile file)
        {
            if (file.Kind != FileKind.Script)
            {
                Select(file.Kind == FileKind.Picture ? new PictureItem(file.Path) : new FileItem(file.Path, file.Kind));
                return;
            }

            try
            {
                var text = await File.ReadAllTextAsync(file.Path);
                (Preview, previewText, Error) = (file, text.Replace("\r\n", "\n").Replace('\r', '\n'), null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Error = e.Message;
            }
            Selected = null;
            Refresh();
        }

        /// <summary>Shows the script of the project again.</summary>
        public void ClosePreview()
        {
            Preview = null;
            Selected = null;
            Refresh();
        }

        /// <summary>Replaces the script of the project with the shown one, as a single step.</summary>
        public void UsePreview()
        {
            if (Preview is null || Folder is null) return;
            document.Commit();
            var files = GetLinks(previewText).Select(x => (Link: x, Folder.Find(x, Preview.Folder)?.Path)).ToArray();

            Project.Script = previewText;
            Project.ScriptFolder = Folder.Path;
            Project.ScriptFiles.Clear();
            foreach (var (link, path) in files)
            {
                if (path is not null) Project.ScriptFiles[link] = path;
            }
            Preview = null;
            Complete();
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
            var items = new List<ImportItem>();
            var passages = 0;
            foreach (var block in ScriptAnalyzer.Analyze(Preview is null ? Project.Script : previewText))
            {
                ImportItem? item = block switch
                {
                    ScriptHeading heading => new HeadingItem(heading.Text, heading.Level),
                    ScriptPassage passage => new PassageItem(passage.Text, ++passages),
                    ScriptFile file => CreateFile(file.Link),
                    _ => null,
                };
                if (item is not null) items.Add(item);
            }
            Items = items;

            // Files of the folder do not have to be in the script
            if (Selected is not (null or FileItem or PictureItem) && !items.Contains(Selected)) Selected = null;
            ItemsChanged?.Invoke();
            SelectionChanged?.Invoke();
        }

        private ImportItem? CreateFile(string link)
        {
            var path = Preview is null ? Project.ScriptFiles.GetValueOrDefault(link) : null;
            // Links can also be added while the text is edited
            path ??= Folder?.Find(link, Preview?.Folder ?? "")?.Path;
            // Other notes can be embedded like files
            if (path is null) return Path.GetExtension(link).ToLowerInvariant() is "" or ".md" ? null : new MissingItem(link);
            return FileKinds.Get(path) switch
            {
                FileKind.Picture => new PictureItem(path),
                FileKind.Script => null,
                var kind => new FileItem(path, kind),
            };
        }

        public void Select(ImportItem? item)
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
