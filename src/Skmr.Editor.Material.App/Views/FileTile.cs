using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Views.Explorer;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components;
using System;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.Material.App.Views
{
    /// <summary>A file with its picture, how loud it is, and what the user wrote down about it. It is used again for other files while scrolling.</summary>
    internal class FileTile : Border
    {
        public const double StripHeight = 20, TextHeight = 56;

        private const int MaximumTags = 4;

        private readonly MainViewModel vm;
        private readonly Image image = new() { Stretch = Stretch.UniformToFill };
        private readonly Border icon = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock length = Parts.CreateText(size: 11);
        private readonly Border lengthBox;
        private readonly CurveView curve = new();
        private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, MinWidth = 0, MinHeight = 0, Height = StripHeight, CornerRadius = new(0), Foreground = Palette.Selected, Background = Palette.Track };
        private readonly TextBlock state = Parts.CreateText(color: Palette.DimText, size: 11);
        private readonly TextBlock name = Parts.CreateText();
        private readonly TextBlock notes = Parts.CreateText(color: Palette.DimText, size: 11);
        private readonly StackPanel tags = new() { Orientation = Orientation.Horizontal, Spacing = 4, ClipToBounds = true };

        public SourceFile? File { get; private set; }

        public FileTile(MainViewModel vm)
        {
            this.vm = vm;
            lengthBox = new Border
            {
                Background = new SolidColorBrush(Colors.Black, 0.65),
                CornerRadius = new(2),
                Padding = new(5, 1),
                Margin = new(6),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = length,
            };
            name.FontWeight = FontWeight.SemiBold;
            state.Margin = new(8, 0);
            BorderThickness = new(2);
            CornerRadius = new(4);
            ClipToBounds = true;
            Background = Palette.Item;
            Child = new Grid
            {
                RowDefinitions = new RowDefinitions($"*,{StripHeight},{TextHeight}"),
                Children =
                {
                    new Panel { Background = Palette.Track, ClipToBounds = true, Children = { icon, image, lengthBox } }.Row(0),
                    new Panel { Background = Palette.Track, Children = { curve, progress, state } }.Row(1),
                    new StackPanel
                    {
                        Margin = new(8, 7, 8, 0),
                        Spacing = 6,
                        Children = { new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { name.Col(0), notes.Col(1) } }, tags },
                    }.Row(2),
                },
            };
            PointerPressed += (_, e) =>
            {
                if (File is not { } file) return;
                var properties = e.GetCurrentPoint(this).Properties;
                if (!properties.IsLeftButtonPressed && !properties.IsRightButtonPressed) return;
                if (e.ClickCount == 2 && properties.IsLeftButtonPressed) vm.Review(file);
                // Reading the notes again is only useful for something that is opened
                else if (vm.Files.Opened?.Path != file.Path) vm.Files.Open(file);
            };
            var menu = new ContextMenu();
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                if (File is null) return;
                foreach (var (text, isEnabled, run) in Parts.GetCommands(vm, File)) menu.Items.Add(Palette.CreateMenuItem(text, isEnabled, run));
            };
            ContextMenu = menu;
        }

        public void Show(SourceFile file)
        {
            if (File == file) return;
            File = file;
            name.Text = file.Name;
            icon.Child = file.Kind == FileKind.Picture ? null : Parts.CreateIcon(ExplorerCategories.Get(file.Kind).Icon, 40);
            Update();
        }

        /// <summary>Shows what changed in the meantime.</summary>
        public void Update()
        {
            if (File is null) return;
            var summary = vm.Summaries.Get(File);
            var known = vm.Notes.Get(File.Path);
            var item = vm.Queue.Find(File.Path);

            image.Source = summary.Picture;
            icon.IsVisible = summary.Picture is null;
            length.Text = summary.Duration is TimeSpan duration ? VideoTexts.GetDuration(duration) : null;
            lengthBox.IsVisible = length.Text is not null;
            curve.Show(summary.Analysis?.Curve ?? [], known.Times, summary.Duration ?? default);

            var isRunning = item?.State == QueueState.Running;
            progress.IsVisible = isRunning;
            progress.Value = item?.Progress ?? 0;
            var error = summary.Error ?? item?.Error;
            state.Text = isRunning ? string.Create(CultureInfo.InvariantCulture, $"Analyzing {item!.Progress * 100:0} %")
                : item?.State == QueueState.Waiting ? "Waiting for the analysis"
                : error ?? (File.Kind == FileKind.Video && !vm.Library.IsAnalyzed(File) ? "Not analyzed yet" : null);
            state.Foreground = isRunning ? Palette.Text : error is not null && item?.IsActive != true ? Palette.Error : Palette.DimText;

            BorderBrush = vm.Files.Opened?.Path == File.Path ? Palette.Accent : Brushes.Transparent;
            var count = known.Times.Count;
            notes.Text = count == 0 ? null : count == 1 ? "1 note" : $"{count} notes";
            ToolTip.SetTip(this, error is null ? File.Path : $"{File.Path}\n{error}");
            if (!known.Tags.Take(MaximumTags).SequenceEqual(tags.Children.Select(x => (string)x.Tag!)))
            {
                tags.Children.Clear();
                tags.Children.AddRange(known.Tags.Take(MaximumTags).Select(x => new Border { Tag = x, Background = Palette.Popup, CornerRadius = new(10), Padding = new(8, 1, 8, 2), Child = Parts.CreateText(x, size: 11) }));
            }
        }
    }
}
