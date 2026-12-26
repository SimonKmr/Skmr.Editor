using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using SkiaSharp;
using Skmr.Editor.Analyzer;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components.Player;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.Material.App.Views
{
    /// <summary>All analyzers, with a switch for the profile of the chosen folder</summary>
    internal class AnalyzerList : UserControl
    {
        public AnalyzerList(MainViewModel vm)
        {
            var hint = Parts.CreateHint();
            var list = new StackPanel();
            var updates = new List<Action>();
            foreach (var (name, isSound) in new[] { ("Picture", false), ("Sound", true) })
            {
                var analyzers = Analyzers.All.Where(x => x is SoundMeasurementInfo == isSound).ToArray();
                if (analyzers.Length == 0) continue;
                var title = Palette.CreateTitle(name);
                title.Margin = new(8, 0);
                list.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new(12, 16, 12, 6), Children = { AnalysisFolderPanel.CreateMark(analyzers[0]), title } });
                foreach (var analyzer in analyzers) list.Children.Add(CreateRow(vm.Analyzers, analyzer, updates));
            }

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 6,
                        Margin = new(12, 6, 12, 0),
                        Children = { CreateSetting("Folder", Parts.CreateFolderBox(vm.Library)), CreateSetting("Profile", Parts.CreateProfileBox(vm.Profiles)), hint },
                    }.Row(0),
                    new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list }.Row(1),
                },
            };

            void Update()
            {
                foreach (var update in updates) update();
                hint.Text = vm.Profiles.Error ?? (vm.Library.Folder is null ? "Choose a folder to switch its analyzers on and off." : "The switches belong to this folder and the folders in it. They are used by the next analysis.");
                hint.Foreground = vm.Profiles.Error is null ? Palette.DimText : Palette.Error;
            }
            vm.Profiles.OpenedChanged += Update;
            vm.Analyzers.SelectionChanged += Update;
            vm.Library.FolderChanged += Update;
            Update();
        }

        private static Grid CreateSetting(string name, Control control)
            => new() { ColumnDefinitions = new ColumnDefinitions("60,*"), Children = { Parts.CreateText(name, Palette.DimText, 11).Col(0), control.Col(1) } };

        private static Border CreateRow(AnalyzersViewModel vm, AnalyzerInfo analyzer, List<Action> updates)
        {
            var name = Parts.CreateText(analyzer.Name, analyzer.IsAvailable ? Palette.Text : Palette.DimText);
            var toggle = new ToggleSwitch { OnContent = null, OffContent = null, MinWidth = 0, MinHeight = 0, Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, -6) };
            var description = Parts.CreateText(analyzer.Description, Palette.DimText, 11);
            var row = new Border
            {
                Padding = new(12, 8),
                BorderThickness = new(2, 0, 0, 0),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    ColumnSpacing = 12,
                    Children =
                    {
                        toggle.Col(0),
                        new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { name, description } }.Col(1),
                        Parts.CreateText(analyzer.IsAvailable ? null : "not finished", Palette.DimText, 11).Col(2),
                    },
                },
            };
            row.PointerPressed += (_, _) => vm.Select(analyzer);
            var isUpdating = false;
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (!isUpdating) vm.Toggle(analyzer);
            };
            updates.Add(() =>
            {
                isUpdating = true;
                toggle.IsChecked = vm.IsUsed(analyzer);
                toggle.IsEnabled = vm.CanToggle(analyzer);
                toggle.IsVisible = vm.HasProfile;
                isUpdating = false;
                var isSelected = vm.Selected == analyzer;
                row.Background = isSelected ? Palette.Selected : Brushes.Transparent;
                row.BorderBrush = isSelected ? Palette.Accent : Brushes.Transparent;
                name.FontWeight = isSelected ? FontWeight.SemiBold : FontWeight.Normal;
            });
            return row;
        }
    }

    /// <summary>What the chosen analyzer does, and what it finds in the opened video</summary>
    internal class AnalyzerDetails : UserControl
    {
        private readonly MainViewModel vm;
        private readonly PlayerView view;
        private static readonly SKColor boxColor = ToSkia(Palette.Snap);

        /// <summary>No pictures are decoded while it is not visible.</summary>
        public bool IsActive { set => view.IsActive = value; }

        public AnalyzerDetails(MainViewModel vm)
        {
            this.vm = vm;
            var player = new VideoPlayer(vm.Videos) { Overlay = DrawFeatures };
            view = new PlayerView(player);
            var name = Palette.CreateTitle("");
            name.Margin = new(0);
            var description = new TextBlock { FontSize = 12, Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap };
            var rule = Parts.CreateText(color: Palette.Name);
            rule.FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");
            var unit = Parts.CreateText();
            var position = Parts.CreateText(color: Palette.DimText, size: 11);
            var found = Parts.CreateText();
            found.FontWeight = FontWeight.SemiBold;
            var curve = new CurveView
            {
                Height = 70,
                Line = Palette.Accent,
                IsFilled = true,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                GoTo = x =>
                {
                    if (vm.Videos.Selected is { } video) vm.Videos.GoTo((int)Math.Round(x * (video.Length - 1)));
                },
            };
            var foundBox = new Border { Background = Palette.Item, Margin = new(12, 0), Padding = new(12, 7), Child = found };
            var curveHint = Parts.CreateHint();
            curveHint.Margin = new(8);
            curveHint.IsHitTestVisible = false;
            var hint = new TextBlock { FontSize = 12, Foreground = Palette.DimText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            // The shown files are also the ones to try it with
            var videos = Parts.CreateBox();
            videos.Width = 200;
            SourceFile[] choices = [];
            var isUpdating = false;
            videos.SelectionChanged += (_, _) =>
            {
                if (!isUpdating && videos.SelectedIndex >= 0) vm.Files.Open(choices[videos.SelectedIndex]);
            };

            var title = Palette.CreateTitle("Try it");
            title.Margin = new(0);
            title.VerticalAlignment = VerticalAlignment.Center;
            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,1,Auto,*,Auto,Auto"),
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("3*,2*"),
                        ColumnSpacing = 24,
                        Margin = new(12, 6, 12, 12),
                        Children =
                        {
                            new StackPanel { Spacing = 6, Children = { name, description } }.Col(0),
                            new StackPanel { Spacing = 6, Children = { CreateRow("In rules", rule), CreateRow("Result", unit) } }.Col(1),
                        },
                    }.Row(0),
                    new Border { Background = Palette.Border }.Row(1),
                    new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Margin = new(12, 8), Children = { title.Col(0), position.Col(1), videos.Col(2) } }.Row(2),
                    new Panel { Margin = new(12, 0), Children = { view, hint } }.Row(3),
                    foundBox.Row(4),
                    new Panel { Margin = new(12, 8, 12, 12), Children = { curve, curveHint } }.Row(5),
                },
            };

            void UpdateAnalyzer()
            {
                var analyzer = vm.Analyzers.Selected;
                var info = analyzer.Data[0];
                name.Text = analyzer.Name;
                description.Text = analyzer.Description;
                rule.Text = info.Expression;
                unit.Text = info.Kind == DataKind.Feature ? "How many there are in every picture" : "A number for every picture";
                UpdateVideo();
            }
            void UpdateVideos()
            {
                isUpdating = true;
                choices = [.. vm.Library.Shown.Where(x => x.Kind == FileKind.Video)];
                videos.ItemsSource = choices.Select(x => x.Name).ToArray();
                videos.SelectedIndex = Array.FindIndex(choices, x => x.Path == vm.Files.Opened?.Path);
                isUpdating = false;
            }
            void SelectVideo()
            {
                isUpdating = true;
                videos.SelectedIndex = Array.FindIndex(choices, x => x.Path == vm.Files.Opened?.Path);
                isUpdating = false;
                UpdateVideo();
            }
            // Dividing the values again for every step of the playhead would be slow
            float?[] values = [];
            var shownState = (AnalysisState.None, (VideoAnalysis?)null, (VideoInfo?)null);
            void UpdateVideo()
            {
                var video = vm.Videos.Selected;
                var analyzer = vm.Analyzers.Selected;
                shownState = (video?.State ?? AnalysisState.None, video?.Analysis, video?.Info);
                hint.Text = !analyzer.IsAvailable ? "This analyzer is not finished yet" : video is null ? "Choose a video to try it" : null;
                view.IsVisible = foundBox.IsVisible = curve.IsVisible = hint.Text is null;
                var track = video?.Tracks.FirstOrDefault(x => x.Info == analyzer.Data[0]);
                values = track is null ? [] : GetCurve(video!, track);
                curveHint.Text = track is not null || hint.Text is not null || video is null ? null : "The curve of the whole video appears here after its analysis";
                UpdatePosition();
                UpdateResult();
            }
            void UpdatePosition()
            {
                var video = vm.Videos.Selected;
                position.Text = video?.Info is null ? null : $"{video.Name} at {video.Time:h\\:mm\\:ss\\.f}";
                curve.Show(values, position: video?.Info is null ? null : video.Position / (double)Math.Max(1, video.Length - 1));
            }
            void UpdateResult()
            {
                var (analyzers, info) = (vm.Analyzers, vm.Analyzers.Selected.Data[0]);
                found.Foreground = analyzers.Error is null ? Palette.Text : Palette.Error;
                found.Text = analyzers.Error ?? (hint.Text is not null ? "" : analyzers.Result is not { } result ? "Searching…"
                    : info.Kind == DataKind.Feature ? $"Found: {result.Features.Length}"
                    : result.Measurements.TryGetValue(info.Name, out var value) ? $"{info.Name}: {value.ToString("0.#", CultureInfo.InvariantCulture)}" : "There is no value for this picture");
                player.Redraw();
            }
            vm.Library.ShownChanged += UpdateVideos;
            vm.Videos.SelectionChanged += SelectVideo;
            vm.Videos.PositionChanged += UpdatePosition;
            vm.Videos.VideoChanged += x =>
            {
                // Not for every step of the progress
                if (x == vm.Videos.Selected && shownState != (x.State, x.Analysis, x.Info)) UpdateVideo();
            };
            vm.Analyzers.SelectionChanged += UpdateAnalyzer;
            vm.Analyzers.ResultChanged += UpdateResult;
            UpdateVideos();
            UpdateAnalyzer();
        }

        private static Grid CreateRow(string name, Control value) => new() { ColumnDefinitions = new ColumnDefinitions("60,*"), Children = { Parts.CreateText(name, Palette.DimText, 11).Col(0), value.Col(1) } };

        /// <returns>The highest value of each part, from 0 to 1</returns>
        private static float?[] GetCurve(VideoViewModel video, AnalysisTrack track)
        {
            if (video.Analysis is not { } analysis || analysis.Duration <= TimeSpan.Zero || track.Values.Count == 0) return [];
            var result = new float?[Math.Min(track.Values.Count, 1000)];
            for (int i = 0; i < track.Values.Count; i++)
            {
                var part = Math.Clamp((int)(analysis.Frames[i].Time / analysis.Duration * result.Length), 0, result.Length - 1);
                if (track.Values[i] is float value) result[part] = Math.Max(result[part] ?? 0, value / Math.Max(track.Maximum, float.Epsilon));
            }
            for (int i = 1; i < result.Length; i++) result[i] ??= result[i - 1];
            return result;
        }

        private void DrawFeatures(SKCanvas canvas)
        {
            if (vm.Analyzers.Result is not { } result || vm.Videos.Selected?.Info is not { } info) return;
            // The picture is shown smaller than it is
            var unit = Math.Max(1, info.Height / 540f);
            using var line = new SKPaint { Color = boxColor, Style = SKPaintStyle.Stroke, StrokeWidth = 2 * unit, IsAntialias = true };
            using var text = new SKPaint { Color = boxColor, TextSize = 11 * unit, IsAntialias = true };
            var number = 0;
            foreach (var feature in result.Features)
            {
                // The names are the ones of the outermost points of the contour
                var box = new SKRect(feature.Bottom.X, feature.Left.Y, feature.Top.X, feature.Right.Y);
                box.Inflate(4 * unit, 4 * unit);
                canvas.DrawRect(box, line);
                canvas.DrawText($"{feature.Name} {++number}", box.Left, box.Top - 4 * unit, text);
            }
        }

        private static SKColor ToSkia(IBrush brush) => ((ISolidColorBrush)brush).Color is var color ? new(color.R, color.G, color.B) : default;
    }
}
