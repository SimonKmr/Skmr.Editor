using Skmr.Editor.App.Files;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Explorer;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Sound;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Explorer;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components.Explorer;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>The material of the project. Only what is checked can be used by the director.</summary>
    internal class DirectorExplorer : IExplorer
    {
        private readonly MainViewModel vm;
        private readonly Section recordings = new("Recordings");
        private readonly Section videos = new("Videos");
        private readonly Section audio = new("Audio");
        private readonly Section pictures = new("Pictures");
        private readonly Section graphics = new("Motion graphics");
        private IExplorerItem? selected;

        public string? Title => null;
        public IReadOnlyList<ExplorerCategory> Categories { get; } =
            [ExplorerCategories.Videos, ExplorerCategories.Audio, ExplorerCategories.Pictures, ProjectCategories.Recordings, ProjectCategories.MotionGraphics];
        public IReadOnlyList<IExplorerSection> Sections { get; }
        public string? Hint => videos.Items.Count + audio.Items.Count + pictures.Items.Count > 0 ? null : "Videos, music and pictures appear here after they were added in Files.";

        public IReadOnlyList<string> Tags => vm.Notes.GetTags(videos.Items.Concat(audio.Items).Concat(pictures.Items).Cast<FileItem>().Select(x => x.Path));

        public event Action? Changed;
        public event Action? TagsChanged;
        public event Action? DetailsChanged;
        public event Action? SelectionChanged;

        public DirectorExplorer(MainViewModel vm)
        {
            this.vm = vm;
            Sections = [recordings, videos, audio, pictures, graphics];
            vm.Director.Changed += () =>
            {
                Update();
                DetailsChanged?.Invoke();
            };
            vm.Notes.Changed += () => TagsChanged?.Invoke();
            vm.Media.Changed += UpdateDetails;
            vm.Videos.VideoChanged += _ => UpdateDetails();
            vm.Explorer.Loaded += UpdateDetails;
            vm.Director.Rules.ResultsChanged += UpdateDetails;
        }

        private void UpdateDetails()
        {
            if (vm.Director.IsActive) DetailsChanged?.Invoke();
        }

        private void Update()
        {
            var project = vm.Document.Project;
            var takes = vm.Director.Passages.Select(x => x.Take).OfType<Take>().ToArray();
            var items = new List<IExplorerItem>();
            if (takes.Length > 0) items.Add(new RecordingItem("Voice", PlanMaterial.Voice, vm));
            if (takes.Any(x => x.Video is not null)) items.Add(new RecordingItem("Webcam", PlanMaterial.Webcam, vm));
            IEnumerable<IExplorerItem> Find(FileKind kind) => vm.Files.CollectionFiles.Where(x => x.Kind == kind).Select(x => new FileItem(x.Name, x.Path, kind, vm));

            var isChanged = recordings.Update(items);
            isChanged |= videos.Update(Find(FileKind.Video));
            isChanged |= audio.Update(Find(FileKind.Audio));
            isChanged |= pictures.Update(Find(FileKind.Picture));
            isChanged |= graphics.Update(project.Templates.Select(x => new GraphicItem(x.Name, vm)));
            if (!isChanged) return;
            Changed?.Invoke();
            TagsChanged?.Invoke();
        }

        public bool IsSelected(IExplorerItem item) => item.Equals(selected);

        public void Select(IExplorerItem item)
        {
            selected = item;
            SelectionChanged?.Invoke();
        }

        private class Section(string name) : IExplorerSection
        {
            public string Name => name;
            public IReadOnlyList<IExplorerItem> Items { get; private set; } = [];

            public bool Update(IEnumerable<IExplorerItem> items)
            {
                var list = items.ToArray();
                if (list.SequenceEqual(Items)) return false;
                Items = list;
                return true;
            }
        }

        /// <param name="Material">See <see cref="PlanMaterial"/></param>
        private abstract record Item(string Name, string Material, MainViewModel Vm) : IExplorerItem
        {
            public abstract ExplorerCategory? Category { get; }
            public bool HasPicture => true;
            public virtual IReadOnlyList<string> Tags => [];
            public virtual IReadOnlyList<string> Keywords => [];
            public virtual bool? IsChecked => Vm.Director.IsUsed(Material);
            public void Check(bool isChecked) => Vm.Director.SetUsed(Material, isChecked);
            public abstract ExplorerDetails GetDetails();

            /// <returns>What the selected passage would show, null if it can not be shown</returns>
            protected virtual PlanContent? CreateContent(Directing.PlanPassage passage) => null;

            public IReadOnlyList<ExplorerCommand> Commands => CanShow ? [new("Use for the selected passage", null, Open)] : [];
            protected abstract bool CanShow { get; }

            // In the column that fits best, unless another one is selected
            public void Open()
            {
                if (!CanShow || Vm.Director.SelectedPassage is not { } passage || CreateContent(passage) is not PlanContent content) return;
                var kind = content.Kind == PlanContentKind.Graphic ? PlanColumnKind.Graphic : PlanColumnKind.Picture;
                var column = Vm.Director.SelectedColumn ?? Vm.Director.Columns.FirstOrDefault(x => x.Kind == kind) ?? Vm.Director.Columns.FirstOrDefault();
                if (column is not null) Vm.Director.SetContent(passage, column, content);
            }
        }

        private record RecordingItem(string Name, string Material, MainViewModel Vm) : Item(Name, Material, Vm)
        {
            public override ExplorerCategory Category => ProjectCategories.Recordings;
            private bool IsWebcam => Material == PlanMaterial.Webcam;
            protected override bool CanShow => IsWebcam;
            protected override PlanContent CreateContent(Directing.PlanPassage passage) => new(PlanContentKind.Webcam);

            public override ExplorerDetails GetDetails()
            {
                var passages = Vm.Director.Passages;
                var takes = passages.Select(x => x.Take).OfType<Take>().Where(x => !IsWebcam || x.Video is not null).ToArray();
                var state = $"{takes.Length} of {passages.Count} passages, {VideoTexts.GetDuration(TimeSpan.FromSeconds(takes.Sum(x => x.UsedLength)))}";
                if (takes.Length == 0) return new(State: state);
                if (IsWebcam) return new(Vm.Media.Get(takes[0].Video!).Picture, State: state);
                return new(Vm.Media.Get(takes[0].Path).Waveform is { } waveform ? new WaveformImage(waveform) : null, State: state);
            }
        }

        private record FileItem(string Name, string Path, FileKind Kind, MainViewModel Vm) : Item(Name, Path, Vm)
        {
            public override ExplorerCategory Category => ExplorerCategories.Get(Kind);
            public override IReadOnlyList<string> Tags => Vm.Notes.Get(Path).Tags;
            public override IReadOnlyList<string> Keywords => [.. Vm.Notes.Get(Path).Times.Select(x => x.Name)];
            // Pictures are only shown where they were chosen
            public override bool? IsChecked => Kind == FileKind.Picture ? null : base.IsChecked;
            protected override bool CanShow => Kind != FileKind.Audio;
            protected override PlanContent CreateContent(Directing.PlanPassage passage) => Vm.Director.CreateFile(Path);

            public override ExplorerDetails GetDetails()
            {
                var file = Vm.Media.Get(Path);
                if (file.Error is string error) return new(State: error, HasProblem: true, ToolTip: Path);
                var length = file.Duration is TimeSpan duration ? VideoTexts.GetDuration(duration) : null;
                if (Kind == FileKind.Audio) return new(file.Waveform is { } waveform ? new WaveformImage(waveform) : null, State: length, ToolTip: Path);
                if (Kind == FileKind.Picture || Vm.Videos.Find(Path) is not { } video) return new(file.Picture, State: length, ToolTip: Path);

                var isOutdated = Vm.Director.Rules.IsOutdated(video);
                var isAnalyzed = video.Analysis is not null && !isOutdated;
                var state = video.State != AnalysisState.None ? VideoTexts.GetState(video) : video.AnalysisError ?? $"{length}, {GetRulesState(video)}";
                return new(file.Picture, State: state, Progress: video.State == AnalysisState.Running ? video.Progress : null, HasProblem: video.AnalysisError is not null, ToolTip: Path,
                    Command: isAnalyzed || video.Info is null ? null
                        : video.State == AnalysisState.None ? new("Analyze", isOutdated ? "Measures the loudness, which the rules use" : "Measures the video, so that the rules can choose its best parts", () => Vm.Director.Rules.Analyze(video))
                        : new("Cancel", null, () => Vm.Videos.Cancel(video)));
            }

            private string GetRulesState(VideoViewModel video)
            {
                if (video.Analysis is null) return "no rules yet";
                return (Vm.Director.Rules.Get(video) is { HasScenes: true } rules ? rules.Shots.Count : (int?)null) switch
                {
                    null => "everything",
                    1 => "1 scene",
                    var count => $"{count} scenes",
                };
            }
        }

        private record GraphicItem(string Name, MainViewModel Vm) : Item(Name, PlanMaterial.GetGraphic(Name), Vm)
        {
            public override ExplorerCategory Category => ProjectCategories.MotionGraphics;
            protected override bool CanShow => true;
            protected override PlanContent CreateContent(Directing.PlanPassage passage) => Vm.Director.CreateGraphic(Name, passage);

            public override ExplorerDetails GetDetails()
            {
                var blocks = BlockKinds.All.Where(x => Vm.Blocks.GetBlockTemplate(x) == Name).Select(x => x == BlockKinds.Picture ? "pictures" : $"headings {x}").ToArray();
                return new(Vm.Director.Pictures.Get(new(PlanContentKind.Graphic, Name, Name, Vm.Files.CollectionFiles.FirstOrDefault(x => x.Kind == FileKind.Picture)?.Path ?? "")),
                    State: blocks.Length > 0 ? "for " + string.Join(", ", blocks) : null);
            }
        }
    }
}
