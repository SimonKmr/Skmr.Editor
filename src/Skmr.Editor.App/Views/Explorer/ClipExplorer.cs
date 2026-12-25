using Avalonia.Input;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Files;
using Skmr.Editor.App.Views.Timeline.Notes;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.UI.Components.Explorer;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.App.Views.Explorer
{
    /// <summary>Everything in the project that can be added to the video, sorted by its kind</summary>
    internal class ClipExplorer : IExplorer
    {
        private readonly MainViewModel vm;
        private readonly ClipTimelineControl timeline;
        private readonly Section[] sections;
        private IExplorerItem? selected;

        public string? Title => null;
        public IReadOnlyList<ExplorerCategory> Categories { get; } = [ExplorerCategories.Videos, ExplorerCategories.Audio, ExplorerCategories.Pictures, ExplorerCategories.MotionGraphics];
        public IReadOnlyList<IExplorerSection> Sections => sections;
        public string? Hint => vm.Explorer.Items.All(x => x.Kind == ExplorerKind.MotionGraphics) ? "Videos, sounds and pictures appear here after they were added in Files." : null;

        public IReadOnlyList<string> Tags => vm.Notes.GetTags(vm.Explorer.Items.Where(x => x.Kind != ExplorerKind.MotionGraphics).Select(x => x.Source));

        public event Action? Changed;
        public event Action? TagsChanged;
        public event Action? DetailsChanged;
        public event Action? SelectionChanged;

        public ClipExplorer(MainViewModel vm, ClipTimelineControl timeline)
        {
            this.vm = vm;
            this.timeline = timeline;
            sections =
            [
                new(this, ExplorerKind.MotionGraphics, ExplorerCategories.MotionGraphics),
                new(this, ExplorerKind.Videos, ExplorerCategories.Videos),
                new(this, ExplorerKind.Audio, ExplorerCategories.Audio),
                new(this, ExplorerKind.Pictures, ExplorerCategories.Pictures),
            ];
            vm.Explorer.ItemsChanged += () =>
            {
                foreach (var section in sections) section.Update();
                Changed?.Invoke();
                TagsChanged?.Invoke();
            };
            vm.Notes.Changed += () => TagsChanged?.Invoke();
            vm.Explorer.Loaded += () => DetailsChanged?.Invoke();
        }

        public bool IsSelected(IExplorerItem item) => item.Equals(selected);

        public void Select(IExplorerItem item)
        {
            selected = item;
            SelectionChanged?.Invoke();
        }

        private class Section : IExplorerSection
        {
            private readonly ClipExplorer explorer;
            private readonly ExplorerKind kind;
            private readonly ExplorerCategory category;

            public string Name => category.Name;
            public IReadOnlyList<IExplorerItem> Items { get; private set; } = [];
            public ExplorerCommand? Command => kind != ExplorerKind.MotionGraphics || !explorer.vm.Explorer.HasScriptGraphics ? null
                : new("Add from script", "Adds the graphics of all headings and pictures in the script one after the other, beginning at the playhead", explorer.vm.Clips.InsertScriptGraphics);

            public Section(ClipExplorer explorer, ExplorerKind kind, ExplorerCategory category)
            {
                (this.explorer, this.kind, this.category) = (explorer, kind, category);
                Update();
            }

            public void Update()
                => Items = [.. explorer.vm.Explorer.Items.Where(x => x.Kind == kind).Select(x => new ClipItem(x, category, explorer.vm, explorer.timeline))];
        }

        private record ClipItem(ExplorerItem Item, ExplorerCategory? Category, MainViewModel Main, ClipTimelineControl Timeline) : IExplorerItem
        {
            public string Name => Item.Name;
            public bool HasPicture => true;

            private FileNotes Notes => Item.Kind == ExplorerKind.MotionGraphics ? FileNotes.Empty : Main.Notes.Get(Item.Source);
            public IReadOnlyList<string> Tags => Notes.Tags;

            // With the markers that are visible in it
            public IReadOnlyList<string> Keywords => [Path.GetFileName(Item.Source), .. Notes.Times.Where(x => !x.IsSegment && (Item.Segment is null || x.Start >= Item.Segment.Start && x.Start < Item.Segment.End)).Select(x => x.Name)];

            private Composition? Graphic => Item.Kind == ExplorerKind.MotionGraphics ? Main.Document.Project.FindTemplate(Item.Source) : null;

            public IReadOnlyList<ExplorerCommand> Commands => Item.Kind != ExplorerKind.MotionGraphics ? [new("Add at playhead", null, Open)] :
            [
                new("Add at playhead", null, Open),
                new("Edit in Motion Graphics", null, () =>
                {
                    if (Graphic is { } graphic) Main.EditTemplate(graphic, null);
                }),
            ];

            public ExplorerDetails GetDetails()
            {
                var file = Main.Explorer.GetFile(Item);
                var title = Item.Segment is null ? Name : $"{Name}\n{Path.GetFileName(Item.Source)}, {NoteTexts.GetTime(Item.Segment)}{(Item.Segment.Text == "" ? "" : "\n" + Item.Segment.Text)}";
                (double, double)? range = Item.Segment is { End: TimeSpan end } segment ? (segment.Start.TotalSeconds, end.TotalSeconds) : null;
                return new(
                    Item.Kind != ExplorerKind.Audio ? Main.Explorer.GetPicture(Item) : file?.Waveform is { } waveform ? new WaveformImage(waveform, range: range) : null,
                    Length: Main.Explorer.GetDuration(Item) is TimeSpan time ? VideoTexts.GetDuration(time) : null,
                    HasProblem: file?.Error is not null,
                    ToolTip: file?.Error is string error ? $"{title}\n{error}" : $"{title}\nDrag it to a track, or double click to add it at the playhead",
                    Mark: Item.Segment is null ? null : NoteColors.Get(Item.Segment.Color));
            }

            private Layer? CreateClip() => Item.Kind != ExplorerKind.MotionGraphics ? Main.Clips.Create(Item.Source, Item.Segment) : Graphic is { } graphic ? Main.Clips.Create(graphic) : null;

            public void Open()
            {
                if (CreateClip() is { } clip) Main.Clips.InsertAtPlayhead(clip);
            }

            public IExplorerDrag? BeginDrag() => CreateClip() is { } clip ? new ClipDrag(Timeline, Timeline.CreateDrag(clip)) : null;
        }

        private class ClipDrag(ClipTimelineControl timeline, ITimelineDrag drag) : IExplorerDrag
        {
            public void Move(PointerEventArgs e) => timeline.Drag(drag, e);
            public void Drop(PointerEventArgs e) => timeline.Drop(drag, e);
            public void Cancel() => timeline.CancelDrag();
        }
    }
}
