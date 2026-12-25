using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Files;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Explorer;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.IO;

namespace Skmr.Editor.MotionGraphics.UI.Views.Director
{
    /// <summary>The material to the left, the plan in the middle and the settings to the right. Below them is an example of the video, and the source of its selected clip.</summary>
    internal class DirectorControl : UserControl
    {
        private const double HeaderWidth = 160;

        private readonly DirectorViewModel vm;

        public DirectorControl(MainViewModel main)
        {
            vm = main.Director;
            var analysis = new AnalysisTimeline(main);
            var video = new TimelineView(new ExampleTimeline(main), HeaderWidth);
            var source = new TimelineView(analysis, HeaderWidth);
            var videoDetails = CreateText();
            var sourceDetails = CreateText();
            var hint = CreateText();
            hint.Text = "Select a clip with a video to see where it comes from, and to choose another part of it.";
            hint.VerticalAlignment = VerticalAlignment.Top;
            hint.Margin = new(16, 12);

            var play = Palette.CreateButton("▶  Play", "Play or stop (Space)", vm.Playback.TogglePlaying);
            play.Background = Palette.Item;
            vm.Playback.IsPlayingChanged += () => play.Content = vm.Playback.IsPlaying ? "■  Stop" : "▶  Play";
            var analyze = Palette.CreateButton("Analyze", "Finds cuts and hectic movements, so that only the calm parts are used", () =>
            {
                if (vm.SelectedVideo is { } selected) main.Videos.Analyze(selected);
            });
            analyze.Background = Palette.Item;

            Background = Palette.Border;
            Focusable = false;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("1.08*,4,*"),
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("300,1,*,1,290"),
                        Children =
                        {
                            new ExplorerView(new DirectorExplorer(main), ExplorerLayout.Rows).Col(0),
                            new PlanView(main).Col(2),
                            new DirectorSettings(main).Col(4),
                        },
                    }.Row(0),
                    new GridSplitter { Background = Palette.Border, ResizeDirection = GridResizeDirection.Rows, Focusable = false }.Row(1),
                    new Grid
                    {
                        RowDefinitions = new RowDefinitions("30,1.2*,30,*"),
                        Children =
                        {
                            CreateBar("Video", videoDetails, play).Row(0),
                            video.Row(1),
                            CreateBar("Analysis", sourceDetails, analyze).Row(2),
                            new Border { Background = Palette.Background, Child = hint }.Row(3),
                            source.Row(3),
                            new SourceBand(vm, analysis, video, source, HeaderWidth).Row(0).RowSpan(4),
                        },
                    }.Row(2),
                },
            };

            void UpdateSource()
            {
                var selected = vm.SelectedVideo;
                source.IsVisible = selected is not null;
                hint.IsVisible = selected is null;
                analyze.IsVisible = selected is { Analysis: null, State: AnalysisState.None, Info: not null };
                sourceDetails.Text = selected is null ? "" : $"of the selected clip: {Path.GetFileName(selected.Path)}{(selected.State == AnalysisState.None && selected.AnalysisError is null ? "" : ", " + VideoTexts.GetState(selected))}{(vm.CanChoosePart ? "" : vm.SelectedClip is { } clip && vm.IsWebcam(clip) ? ", which has to fit to the voice" : ", the first clip of a passage decides where it begins")}";
            }
            vm.ExampleChanged += () =>
            {
                var project = vm.Example.Project;
                videoDetails.Text = vm.CanCreateVideo ? $"an example of how it could look, {VideoTexts.GetDuration(TimeSpan.FromSeconds(project.Length / (double)project.Fps))}" : "";
                play.IsEnabled = vm.CanCreateVideo;
                UpdateSource();
            };
            main.Videos.VideoChanged += x =>
            {
                if (x == vm.SelectedVideo) UpdateSource();
            };
            UpdateSource();
        }

        private static TextBlock CreateText() => new() { FontSize = 12, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

        private static Border CreateBar(string name, TextBlock details, Button button)
        {
            var title = Palette.CreateTitle(name);
            title.Margin = new(8, 0, 12, 0);
            title.VerticalAlignment = VerticalAlignment.Center;
            return new Border
            {
                Background = Palette.Background,
                Padding = new(0, 0, 12, 0),
                Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { title.Col(0), details.Col(1), button.Col(2) } },
            };
        }

        /// <returns>null if the key does nothing here</returns>
        public Action? GetCommand(Key key, bool isShift)
        {
            var step = isShift ? 10 : 1;
            return key switch
            {
                Key.Space when vm.CanCreateVideo => vm.Playback.TogglePlaying,
                Key.Left or Key.PageUp => () => vm.Playback.GoTo(vm.Playback.CurrentFrame - step),
                Key.Right or Key.PageDown => () => vm.Playback.GoTo(vm.Playback.CurrentFrame + step),
                Key.Home => () => vm.Playback.GoTo(0),
                Key.End => () => vm.Playback.GoTo(vm.Example.Project.Length - 1),
                Key.Up => () => SelectNext(-1),
                Key.Down => () => SelectNext(1),
                _ => null,
            };
        }

        private void SelectNext(int offset)
        {
            var index = (vm.SelectedPassage?.Number ?? 0) - 1 + offset;
            if (index >= 0 && index < vm.Passages.Count) vm.Select(vm.Passages[index], vm.SelectedColumn);
        }
    }
}
