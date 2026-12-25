using Skmr.Editor.MotionGraphics.UI.Directing;
using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Explorer;
using Skmr.Editor.MotionGraphics.UI.Views.Files;
using Skmr.Editor.UI.Components.Explorer;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Director
{
    /// <summary>Everything that a passage can show. Has to be disposed when it is not visible anymore.</summary>
    internal sealed class ContentExplorer : IExplorer, IDisposable
    {
        private readonly MainViewModel vm;
        private readonly PlanContent? selected;
        private readonly Action<PlanContent?> choose;
        private readonly Action close;

        public string Title => "Show during this passage";
        public IReadOnlyList<ExplorerCategory> Categories { get; } = [ExplorerCategories.MotionGraphics, ExplorerCategories.Videos, ExplorerCategories.Pictures];
        public IReadOnlyList<IExplorerSection> Sections { get; }
        public IReadOnlyList<ExplorerCommand> Commands { get; }
        public string? Hint => null;

        // The list only exists for a short time
        event Action? IExplorer.Changed { add { } remove { } }
        event Action? IExplorer.SelectionChanged { add { } remove { } }
        public event Action? DetailsChanged;

        /// <param name="choose">Receives null for the content that comes from the script</param>
        /// <param name="close">Nothing else was chosen</param>
        public ContentExplorer(MainViewModel vm, PlanPassage passage, PlanColumn column, Action<PlanContent?> choose, Action close)
        {
            this.close = close;
            this.vm = vm;
            this.choose = choose;
            var director = vm.Director;
            selected = director.GetContents(passage, column, out var isAutomatic).FirstOrDefault();
            Commands =
            [
                new("Automatic", "What comes from the script, or something that fills the gap", () => choose(null)),
                new("Nothing", "The columns to the right become visible", () => choose(new(PlanContentKind.Nothing))),
            ];

            Section CreateFiles(FileKind kind) => new(ExplorerCategories.Get(kind).Name, [.. vm.Files.ProjectFiles.Where(x => x.Kind == kind)
                .Select(x => new ContentItem(x.Name, ExplorerCategories.Get(kind), director.CreateFile(x.Path), null, vm))]);
            var webcam = new Section("Webcam", passage.Take is { Video: string path } take ? [new ContentItem($"Take {take.Number}", ExplorerCategories.Videos, new(PlanContentKind.Webcam), path, vm)] : []);
            var graphics = new Section("Motion graphics", [.. vm.Document.Project.Templates.Select(x => new ContentItem(x.Name, ExplorerCategories.MotionGraphics, director.CreateGraphic(x.Name, passage), null, vm))]);
            var (videos, pictures) = (CreateFiles(FileKind.Video), CreateFiles(FileKind.Picture));
            // What fits to the column comes first
            Sections = column.Kind == PlanColumnKind.Graphic ? [graphics, pictures, videos, webcam] : [webcam, videos, pictures, graphics];
            vm.Media.Changed += UpdateDetails;
            director.Pictures.Loaded += UpdateDetails;
        }

        public void Dispose()
        {
            vm.Media.Changed -= UpdateDetails;
            vm.Director.Pictures.Loaded -= UpdateDetails;
        }

        private void UpdateDetails() => DetailsChanged?.Invoke();

        public bool IsSelected(IExplorerItem item) => ((ContentItem)item).Content is var content && content.Kind == selected?.Kind && content.Source == selected.Source;

        public void Select(IExplorerItem item) => choose(((ContentItem)item).Content);

        public void SelectAgain(IExplorerItem item) => close();

        private record Section(string Name, IReadOnlyList<IExplorerItem> Items) : IExplorerSection;

        /// <param name="Video">Of the webcam</param>
        private record ContentItem(string Name, ExplorerCategory? Category, PlanContent Content, string? Video, MainViewModel Vm) : IExplorerItem
        {
            public bool HasPicture => true;

            public ExplorerDetails GetDetails()
            {
                if (Content.Kind == PlanContentKind.Graphic) return new(Vm.Director.Pictures.Get(Content));
                var file = Vm.Media.Get(Video ?? Content.Source);
                return new(file.Picture, file.Duration is TimeSpan length ? VideoTexts.GetDuration(length) : null, HasProblem: file.Error is not null, ToolTip: file.Error ?? file.Path);
            }
        }
    }
}
