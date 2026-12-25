using Skmr.Editor.App.Directing;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Explorer;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Views.Explorer;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.Material.Views.Timeline.Notes;
using Skmr.Editor.UI.Components.Explorer;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>Everything that a passage can show. Has to be disposed when it is not visible anymore.</summary>
    internal sealed class ContentExplorer : IExplorer, IDisposable
    {
        private readonly MainViewModel vm;
        private readonly PlanContent? selected;
        private readonly Action<PlanContent?> choose;
        private readonly Action close;

        public string Title => "Show during this passage";
        public IReadOnlyList<ExplorerCategory> Categories { get; } = [ProjectCategories.MotionGraphics, ExplorerCategories.Videos, ExplorerCategories.Pictures];
        public IReadOnlyList<IExplorerSection> Sections { get; }
        public IReadOnlyList<ExplorerCommand> Commands { get; }
        public string? Hint => null;
        public IReadOnlyList<string> Tags { get; }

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

            Section CreateFiles(FileKind kind) => new(ExplorerCategories.Get(kind).Name, [.. vm.Files.CollectionFiles.Where(x => x.Kind == kind)
                .SelectMany(x => vm.Notes.Get(x.Path).Times.Where(y => y.IsSegment && kind == FileKind.Video)
                    // The segments follow their file
                    .Select(y => new ContentItem(y.Name, ExplorerCategories.Videos, DirectorViewModel.CreateSegment(x.Path, y), null, vm, y))
                    .Prepend(new(x.Name, ExplorerCategories.Get(kind), director.CreateFile(x.Path), null, vm)))]);
            var webcam = new Section("Webcam", passage.Take is { Video: string path } take ? [new ContentItem($"Take {take.Number}", ExplorerCategories.Videos, new(PlanContentKind.Webcam), path, vm)] : []);
            var graphics = new Section("Motion graphics", [.. vm.Document.Project.Templates.Select(x => new ContentItem(x.Name, ProjectCategories.MotionGraphics, director.CreateGraphic(x.Name, passage), null, vm))]);
            var (videos, pictures) = (CreateFiles(FileKind.Video), CreateFiles(FileKind.Picture));
            Tags = vm.Notes.GetTags(vm.Files.CollectionFiles.Where(x => x.Kind is FileKind.Video or FileKind.Picture).Select(x => x.Path));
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

        public bool IsSelected(IExplorerItem item) => ((ContentItem)item).Content is var content && content.Kind == selected?.Kind && content.Source == selected.Source
            && (content.End is null ? selected.End is null : content.Start == selected.Start && content.End == selected.End);

        public void Select(IExplorerItem item) => choose(((ContentItem)item).Content);

        public void SelectAgain(IExplorerItem item) => close();

        private record Section(string Name, IReadOnlyList<IExplorerItem> Items) : IExplorerSection;

        /// <param name="Video">Of the webcam</param>
        /// <param name="Segment">null for the whole file</param>
        private record ContentItem(string Name, ExplorerCategory? Category, PlanContent Content, string? Video, MainViewModel Vm, TimeNote? Segment = null) : IExplorerItem
        {
            public bool HasPicture => true;

            private FileNotes Notes => Content.Kind == PlanContentKind.File ? Vm.Notes.Get(Content.Source) : FileNotes.Empty;
            public IReadOnlyList<string> Tags => Notes.Tags;
            public IReadOnlyList<string> Keywords => Content.Kind == PlanContentKind.File ? [Path.GetFileName(Content.Source), .. Notes.GetMarkers(Segment).Select(x => x.Name)] : [];

            public ExplorerDetails GetDetails()
            {
                if (Content.Kind == PlanContentKind.Graphic) return new(Vm.Director.Pictures.Get(Content));
                var file = Vm.Media.Get(Video ?? Content.Source);
                if (Segment is { End: TimeSpan end })
                {
                    return new(Vm.Media.GetFrame(file, Segment), VideoTexts.GetDuration(end - Segment.Start), HasProblem: file.Error is not null, Mark: NoteColors.Get(Segment.Color),
                        ToolTip: file.Error ?? NoteTexts.GetDescription(Content.Source, Segment));
                }
                return new(file.Picture, file.Duration is TimeSpan length ? VideoTexts.GetDuration(length) : null, HasProblem: file.Error is not null, ToolTip: file.Error ?? file.Path);
            }
        }
    }
}
