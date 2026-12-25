using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Timeline;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>An example of the video that the plan creates, and below it the source of its selected clip</summary>
    internal class ExampleControl : UserControl
    {
        private const double HeaderWidth = 160;

        private readonly DirectorViewModel vm;

        public ExampleControl(MainViewModel main)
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
            var analyze = Palette.CreateButton("Analyze", "Measures the video, so that the rules can choose its best parts", () =>
            {
                if (vm.SelectedVideo is { } selected) vm.Rules.Analyze(selected);
            });
            analyze.Background = Palette.Item;

            var curves = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var shownCurves = Array.Empty<string>();
            var updates = new List<Action>();
            void UpdateCurves()
            {
                // The buttons stay while a slider is dragged
                string[] names = [.. analysis.Curves.Select(x => x.Name)];
                if (!names.SequenceEqual(shownCurves))
                {
                    shownCurves = names;
                    curves.Children.Clear();
                    updates.Clear();
                    // There can be many notes
                    var notes = new MenuFlyout();
                    foreach (var name in names)
                    {
                        void Toggle()
                        {
                            if (Find(name) is { } curve) analysis.ToggleCurve(curve);
                        }
                        if (Find(name)!.IsNote)
                        {
                            if (notes.Items.Count == 0) AddNotes(notes);
                            var item = new MenuItem { Header = Palette.Escape(name), ToggleType = MenuItemToggleType.CheckBox, StaysOpenOnClick = true };
                            item.Click += (_, _) => Toggle();
                            notes.Items.Add(item);
                            updates.Add(() => item.IsChecked = analysis.IsCurveVisible(Find(name)!));
                            continue;
                        }
                        var button = Palette.CreateButton(name[(name.LastIndexOf(':') + 1)..].TrimEnd(')'), $"Shows or hides the curve {name}", Toggle);
                        curves.Children.Add(button);
                        updates.Add(() => Palette.SetAccent(button, analysis.IsCurveVisible(Find(name)!)));
                    }
                }
                foreach (var update in updates) update();
            }
            AnalysisCurve? Find(string name) => analysis.Curves.FirstOrDefault(x => x.Name == name);
            void AddNotes(MenuFlyout menu)
            {
                var button = Palette.CreateButton("Notes  ⌄", "Shows or hides curves of the tags, markers and segments that were added in Files", () => { });
                button.Flyout = menu;
                curves.Children.Add(button);
                updates.Add(() => Palette.SetAccent(button, analysis.Curves.Any(x => x.IsNote && analysis.IsCurveVisible(x))));
            }
            analysis.CurvesChanged += UpdateCurves;

            Background = Palette.Border;
            Focusable = false;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("30,1.2*,30,*"),
                Children =
                {
                    CreateBar("Video", videoDetails, play).Row(0),
                    video.Row(1),
                    CreateBar("Analysis", sourceDetails, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 }.With(curves, analyze)).Row(2),
                    new Border { Background = Palette.Background, Child = hint }.Row(3),
                    source.Row(3),
                    new SourceBand(vm, analysis, video, source, HeaderWidth).Row(0).RowSpan(4),
                },
            };

            void UpdateSource()
            {
                var selected = vm.SelectedVideo;
                source.IsVisible = selected is not null;
                hint.IsVisible = selected is null;
                analyze.IsVisible = selected is not null && vm.Rules.CanAnalyze(selected);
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
            // Also while the rules have problems
            vm.Rules.Changed += UpdateSource;
            UpdateSource();
        }

        private static TextBlock CreateText() => new() { FontSize = 12, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

        private static Border CreateBar(string name, TextBlock details, Control button)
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
                _ => GetPlanCommand(vm, key),
            };
        }

        /// <summary>The plan and the example show the same selected passage.</summary>
        public static Action? GetPlanCommand(DirectorViewModel vm, Key key)
        {
            return key switch
            {
                Key.Up => () => SelectNext(-1),
                Key.Down => () => SelectNext(1),
                _ => null,
            };

            void SelectNext(int offset)
            {
                var index = (vm.SelectedPassage?.Number ?? 0) - 1 + offset;
                if (index >= 0 && index < vm.Passages.Count) vm.Select(vm.Passages[index], vm.SelectedColumn);
            }
        }
    }
}
