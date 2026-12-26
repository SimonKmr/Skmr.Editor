using Skmr.Editor.App.Files;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Explorer;
using Skmr.Editor.UI.Components.Explorer;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Views.Explorer
{
    /// <summary>The pictures of the area Files, one of them can be chosen. Has to be disposed when it is not visible anymore.</summary>
    internal sealed class PictureExplorer : IExplorer, IDisposable
    {
        private readonly MainViewModel vm;
        private readonly string selected;
        private readonly Action<string> choose;

        public string Title => "Pictures";
        public IReadOnlyList<ExplorerCategory> Categories => [];
        public IReadOnlyList<IExplorerSection> Sections { get; }
        public IReadOnlyList<ExplorerCommand> Commands { get; }
        public string? Hint => Sections.Any(x => x.Items.Count > 0) ? null : "Pictures appear here after they were added in Files, or if they are in the folder that is opened there.";

        // The list only exists for a short time
        event Action? IExplorer.Changed { add { } remove { } }
        event Action? IExplorer.SelectionChanged { add { } remove { } }
        public event Action? DetailsChanged;

        /// <param name="selected">Path of the current picture, can be empty</param>
        /// <param name="browse">Opens the dialog for all other files</param>
        public PictureExplorer(MainViewModel vm, string selected, Action<string> choose, Action browse)
        {
            this.vm = vm;
            this.selected = selected;
            this.choose = choose;
            Commands = [new("Browse…", "Choose another file", browse)];

            var project = vm.Files.CollectionFiles.Where(x => x.Kind == FileKind.Picture).ToArray();
            // The same file can be in both
            var known = project.Select(x => x.Path).ToHashSet(FilesViewModel.PathComparer);
            var folder = vm.Files.Folder?.Files.Where(x => x.Kind == FileKind.Picture && !known.Contains(x.Path)) ?? [];
            Sections =
            [
                new Section("Project", null, CreateItems(project)),
                new Section(System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(vm.Files.Folder?.Path ?? "")), vm.Files.Folder?.Path, CreateItems(folder)),
            ];
            vm.Media.Changed += UpdateDetails;
        }

        private IExplorerItem[] CreateItems(IEnumerable<SourceFile> files)
            => [.. files.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Select(x => new PictureItem(x.Name, x.Path, vm.Media))];

        public void Dispose() => vm.Media.Changed -= UpdateDetails;

        private void UpdateDetails() => DetailsChanged?.Invoke();

        public bool IsSelected(IExplorerItem item) => FilesViewModel.PathComparer.Equals(((PictureItem)item).Path, selected);

        public void Select(IExplorerItem item) => choose(((PictureItem)item).Path);

        public void SelectAgain(IExplorerItem item) => Select(item);

        private record Section(string Name, string? ToolTip, IReadOnlyList<IExplorerItem> Items) : IExplorerSection;

        private record PictureItem(string Name, string Path, MediaViewModel Media) : IExplorerItem
        {
            public ExplorerCategory? Category => ExplorerCategories.Pictures;
            public bool HasPicture => true;

            public ExplorerDetails GetDetails()
            {
                var file = Media.Get(Path);
                return new(file.Picture, HasProblem: file.Error is not null, ToolTip: file.Error is null ? Path : $"{Path}\n{file.Error}");
            }
        }
    }
}
