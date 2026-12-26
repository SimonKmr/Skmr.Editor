using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Explorer;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.Material.Views.Timeline.Notes;
using Skmr.Editor.Material.Views.Timeline.Sounds;
using Skmr.Editor.Material.Views.Timeline.Videos;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Explorer;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.Material.App.Views
{
    /// <summary>The same files as in the library, as a narrow list</summary>
    internal class ShownFiles : IExplorer, IExplorerSection
    {
        private readonly MainViewModel vm;

        public string? Title => null;
        public IReadOnlyList<ExplorerCategory> Categories { get; } = [ExplorerCategories.Videos, ExplorerCategories.Audio, ExplorerCategories.Pictures];
        public IReadOnlyList<IExplorerSection> Sections { get; }
        public string? Hint => vm.Library.Shown.Count > 0 ? null : "There are no files. Choose another folder in the library";

        public string Name => vm.Library.Folder?.Name ?? "All files";
        public string? ToolTip => vm.Library.Folder?.Path;
        public ExplorerCommand? Command { get; }
        public bool IsVisibleWhenEmpty => true;
        public IReadOnlyList<IExplorerItem> Items { get; private set; } = [];

        public event Action? Changed;
        public event Action? DetailsChanged;
        public event Action? SelectionChanged;

        public ShownFiles(MainViewModel vm)
        {
            this.vm = vm;
            Sections = [this];
            Command = new("Change", "Choose another folder or other filters in the library", () => vm.Open(Area.Library));
            vm.Library.ShownChanged += Update;
            vm.Files.OpenedChanged += () => SelectionChanged?.Invoke();
            vm.Notes.Changed += () => DetailsChanged?.Invoke();
            vm.Summaries.Changed += _ => DetailsChanged?.Invoke();
            // Hundreds of them can be canceled at once
            var refresh = Parts.Collect(Refresh);
            vm.Queue.ItemChanged += _ => refresh();
            Update();
        }

        private void Update()
        {
            Items = [.. vm.Library.Shown.Select(x => new Item(x, vm))];
            Changed?.Invoke();
        }

        public bool IsSelected(IExplorerItem item) => ((Item)item).File.Path == vm.Files.Opened?.Path;

        public void Select(IExplorerItem item) => vm.Files.Open(((Item)item).File);

        private record Item(SourceFile File, MainViewModel Main) : IExplorerItem
        {
            public string Name => File.Name;
            public ExplorerCategory? Category => ExplorerCategories.Get(File.Kind);
            public bool HasPicture => File.Kind != FileKind.Audio;
            public IReadOnlyList<string> Tags => Main.Notes.Get(File.Path).Tags;
            public IReadOnlyList<string> Keywords => [.. Main.Notes.Get(File.Path).Times.SelectMany(x => new[] { x.Name, x.Text })];

            public ExplorerDetails GetDetails()
            {
                // The list is only a small part of another area while it is not visible
                if (!Main.IsVisible(PanelIds.FileList)) return new();
                var summary = Main.Summaries.Get(File);
                var item = Main.Queue.Find(File.Path);
                var count = Main.Notes.Get(File.Path).Times.Count;
                var state = item?.State == QueueState.Running ? string.Create(CultureInfo.InvariantCulture, $"Analyzing {item.Progress * 100:0} %")
                    : count > 0 ? count == 1 ? "1 note" : $"{count} notes"
                    : File.Kind == FileKind.Video && !Main.Library.IsAnalyzed(File) ? "Not analyzed" : summary.Duration is TimeSpan duration ? VideoTexts.GetDuration(duration) : null;
                return new(summary.Picture, State: summary.Error ?? state, Progress: item?.State == QueueState.Running ? item.Progress : null, HasProblem: summary.Error is not null, ToolTip: File.Path);
            }
        }

        /// <summary>The list became visible.</summary>
        public void Refresh() => DetailsChanged?.Invoke();
    }

    /// <summary>The opened file: the picture of a video, a picture, or a sound that can be played</summary>
    internal class ViewerPanel : UserControl
    {
        private readonly VideoView video;

        /// <summary>No pictures are decoded while it is not visible.</summary>
        public bool IsActive { set => video.IsActive = value; }

        public ViewerPanel(MainViewModel vm)
        {
            video = new VideoView(vm.Videos);
            var picture = new PictureView(vm.Files);
            var sound = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var play = Palette.CreateButton("", "Play or stop (Space)", vm.Sounds.TogglePlaying);
            play.Background = Palette.Item;
            play.HorizontalAlignment = HorizontalAlignment.Center;
            var problem = Parts.CreateHint();
            problem.HorizontalAlignment = HorizontalAlignment.Center;
            sound.Children.AddRange([Parts.CreateIcon(ExplorerCategories.Audio.Icon, 80), play, problem]);
            var playVideo = Palette.CreateButton("", "Play or stop (Space)", vm.Videos.TogglePlaying);
            playVideo.Background = Palette.Item;
            var videoProblem = Parts.CreateText(color: Palette.DimText, size: 11);
            var hint = new TextBlock { Text = "Choose a file", FontSize = 12, Foreground = Palette.DimText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var name = Parts.CreateText();
            var format = Parts.CreateText(color: Palette.DimText, size: 11);

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children =
                {
                    new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 12, Margin = new(12, 4, 12, 8), Children = { name.Col(0), format.Col(1), videoProblem.Col(2), playVideo.Col(3) } }.Row(0),
                    new Panel { Background = Palette.Track, Children = { video, picture, sound, hint } }.Row(1),
                },
            };

            void Update()
            {
                var file = vm.Files.Opened;
                video.IsVisible = file?.Kind == FileKind.Video;
                picture.IsVisible = file?.Kind == FileKind.Picture;
                sound.IsVisible = file?.Kind == FileKind.Audio;
                hint.IsVisible = file is null;
                name.Text = file?.Name;
                ToolTip.SetTip(name, file?.Path);
                format.Text = file?.Kind switch
                {
                    FileKind.Video => vm.Videos.Selected?.Info is { } info ? VideoTexts.GetFormat(info) : null,
                    FileKind.Picture => picture.Format,
                    FileKind.Audio => vm.Sounds.Selected?.Info is { } info ? $"{info.SampleRate / 1000.0:0.#} kHz, {VideoTexts.GetDuration(info.Duration)}" : null,
                    _ => null,
                };
                playVideo.IsVisible = video.IsVisible;
                playVideo.Content = vm.Videos.IsPlaying ? "■ Stop" : "▶ Play";
                playVideo.IsEnabled = vm.Videos.Selected is { Info: not null, Error: null };
                videoProblem.Text = video.IsVisible ? vm.Videos.PlayError : null;
                play.Content = vm.Sounds.IsPlaying ? "■ Stop" : "▶ Play";
                play.IsEnabled = vm.Sounds.Selected is { Info: not null, Error: null };
                problem.Text = vm.Sounds.Selected?.Error ?? (play.IsEnabled ? vm.Sounds.PlayError : null);
            }
            vm.Files.OpenedChanged += Update;
            vm.Videos.SelectionChanged += Update;
            vm.Videos.VideoChanged += x =>
            {
                if (x == vm.Videos.Selected) Update();
            };
            vm.Videos.PlaybackChanged += Update;
            vm.Sounds.SelectionChanged += Update;
            vm.Sounds.Changed += Update;
            picture.FormatChanged += Update;
            Update();
        }
    }

    /// <summary>Notes, sound and measured values of the opened video or sound</summary>
    internal class TimelinePanel : UserControl
    {
        public TimelinePanel(MainViewModel vm)
        {
            var video = new TimelineView(new VideoTimeline(vm.Videos, vm.Notes), 220);
            var sound = new TimelineView(new SoundTimeline(vm.Sounds, vm.Notes), 220);
            var hint = new TextBlock { FontSize = 12, Foreground = Palette.DimText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Background = Palette.Track;
            Content = new Panel { Children = { video, sound, hint } };

            void Update()
            {
                video.IsVisible = vm.Videos.Selected is { Error: null };
                sound.IsVisible = vm.Sounds.Selected is { Error: null };
                hint.Text = vm.Files.Opened is null ? "Choose a file" : vm.Files.Opened.Kind == FileKind.Picture ? "Pictures have no timeline" : video.IsVisible || sound.IsVisible ? null : "The file can not be read";
            }
            vm.Files.OpenedChanged += Update;
            vm.Videos.SelectionChanged += Update;
            vm.Videos.VideoChanged += _ => Update();
            vm.Sounds.SelectionChanged += Update;
            vm.Sounds.Changed += Update;
            Update();
        }

        /// <returns>What a key does with the opened file, null for nothing</returns>
        public static Action? GetCommand(MainViewModel vm, Key key, bool isShift) => vm.Files.Opened?.Kind switch
        {
            FileKind.Video => VideoPage.GetCommand(vm.Videos, vm.Notes, key, isShift),
            FileKind.Audio => AudioPage.GetCommand(vm.Sounds, vm.Notes, key, isShift),
            _ => null,
        };
    }
}
