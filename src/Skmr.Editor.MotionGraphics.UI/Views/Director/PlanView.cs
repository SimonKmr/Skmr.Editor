using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.Directing;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Explorer;
using Skmr.Editor.MotionGraphics.UI.Views.Files;
using Skmr.Editor.MotionGraphics.UI.Views.Soundbooth;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Director
{
    /// <summary>The passages of the script, and what every column shows during them</summary>
    internal class PlanView : UserControl
    {
        // With its number and the space at the right side
        private const double MinimumSpeechWidth = 330;
        private const double MinimumColumnWidth = 150;
        private const double MinimumCardsWidth = 290;

        private readonly MainViewModel main;
        private readonly DirectorViewModel vm;
        private readonly Panel content = new();
        private readonly Border header = new() { Padding = new(16, 6) };
        private readonly List<Action> updates = [];
        private readonly List<Control> rows = [];
        private bool isCards;
        private string? shown;
        private int shownPassage;

        public PlanView(MainViewModel main)
        {
            (this.main, vm) = (main, main.Director);
            var length = new TextBlock { FontSize = 12, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0) };
            var title = Palette.CreateTitle("Plan");
            title.Margin = new(16, 0, 0, 0);
            title.VerticalAlignment = VerticalAlignment.Center;

            var empty = new TextBlock
            {
                Text = "Choose a script above, its passages appear here. A heading or a picture in it becomes a motion graphic, and gaps are filled with your videos.",
                FontSize = 12,
                Foreground = Palette.DimText,
                TextWrapping = TextWrapping.Wrap,
                Margin = new(16),
            };
            var plan = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children =
                {
                    header.Row(0),
                    new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content }.Row(1),
                },
            };
            // Otherwise the pictures of many columns would be cut off
            var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = plan };
            void Resize() => plan.Width = Math.Max(scroll.Bounds.Width, isCards ? MinimumCardsWidth : MinimumSpeechWidth + vm.Columns.Count * MinimumColumnWidth);
            scroll.SizeChanged += (_, _) => Resize();

            Button list = null!, cards = null!;
            list = Palette.CreateButton("List", "One passage below the other", () => SetCards(false));
            cards = Palette.CreateButton("Cards", "The passages as large pictures", () => SetCards(true));
            void SetCards(bool value)
            {
                isCards = value;
                list.Background = isCards ? Palette.Item : Palette.Accent;
                list.Foreground = isCards ? Palette.Text : Palette.Track;
                cards.Background = isCards ? Palette.Accent : Palette.Item;
                cards.Foreground = isCards ? Palette.Track : Palette.Text;
                shown = null;
                Update();
            }

            Background = Palette.Track;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("42,*"),
                Children =
                {
                    new Grid
                    {
                        Background = Palette.Background,
                        ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
                        Children =
                        {
                            title.Col(0),
                            length.Col(1),
                            new ScriptBox(main) { MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center }.Col(2),
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(12, 0) }.With(list, cards).Col(3),
                        },
                    }.Row(0),
                    empty.Row(1),
                    scroll.Row(1),
                },
            };

            vm.Changed += Update;
            vm.ExampleChanged += () =>
            {
                length.Text = GetLength();
                UpdateDetails();
            };
            main.Media.Changed += UpdateDetails;
            vm.Pictures.Loaded += UpdateDetails;
            SetCards(false);

            string GetLength() => vm.Passages.Count == 0 ? "" : $"{vm.Passages.Count} {(vm.Passages.Count == 1 ? "passage" : "passages")}, "
                + VideoTexts.GetDuration(TimeSpan.FromSeconds(vm.Example.Project.Length / (double)vm.Example.Project.Fps));

            void Update()
            {
                empty.IsVisible = vm.Passages.Count == 0;
                Resize();
                header.IsVisible = !empty.IsVisible;
                if (empty.IsVisible) length.Text = "";
                // Otherwise the list below a cell would lose its place, for example while a slider is dragged
                var state = GetState();
                if (state != shown)
                {
                    shown = state;
                    Create();
                }
                UpdateDetails();
                if (vm.SelectedPassage is { } selected && selected.Number != shownPassage && rows.ElementAtOrDefault(selected.Number - 1) is Control row)
                {
                    shownPassage = selected.Number;
                    // It is arranged later
                    Dispatcher.UIThread.Post(row.BringIntoView, DispatcherPriority.Loaded);
                }
            }
        }

        private void UpdateDetails()
        {
            if (!vm.IsActive) return;
            foreach (var update in updates) update();
        }

        /// <summary>Everything that needs new controls after a change</summary>
        private string GetState() => string.Join("\n", vm.Columns.Select(x => $"{x.Id} {x.Name} {x.Kind}").Concat(vm.Passages.Select(x
            => $"{x.Number} {x.Text} {x.Take?.Path} {x.Take?.Video} {x.Take?.Start} {x.Take?.End} {x.IsSection} {string.Join(";", vm.Columns.Select(y => string.Join(",", vm.GetContents(x, y, out var isAutomatic)) + isAutomatic))}")));

        private ColumnDefinitions CreateColumns() => new("28,2*," + string.Concat(vm.Columns.Select(_ => "*,")) + "70");

        // The cards do not have columns, therefore their names only stand next to each other
        private ColumnDefinitions CreateHeaderColumns() => isCards ? new("0,Auto," + string.Concat(vm.Columns.Select(_ => "Auto,")) + "*") : CreateColumns();

        private void Create()
        {
            updates.Clear();
            rows.Clear();
            header.Child = CreateHeader();
            Panel panel = isCards ? new WrapPanel { Margin = new(10, 0, 10, 12) } : new StackPanel { Margin = new(8, 0, 8, 12) };
            foreach (var passage in vm.Passages) rows.Add(isCards ? CreateCard(passage) : CreateRow(passage));
            panel.Children.AddRange(rows);
            content.Children.Clear();
            content.Children.Add(panel);
        }

        #region Columns

        private Grid CreateHeader()
        {
            var grid = new Grid { ColumnDefinitions = CreateHeaderColumns(), ColumnSpacing = isCards ? 8 : 0 };
            grid.Children.Add(new TextBlock { Text = isCards ? "Columns" : "Speech", FontSize = 12, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center }.Col(1));
            for (int i = 0; i < vm.Columns.Count; i++) grid.Children.Add(CreateColumnButton(vm.Columns[i]).Col(i + 2));

            MenuItem CreateItem(string text, PlanColumnKind kind)
            {
                var item = new MenuItem { Header = text };
                item.Click += (_, _) => vm.AddColumn(kind);
                return item;
            }
            var add = Palette.CreateButton("+ Column", "Another track of the video", () => { });
            add.Foreground = Palette.Accent;
            add.FontSize = 11;
            add.HorizontalAlignment = HorizontalAlignment.Right;
            add.Flyout = new MenuFlyout { Items = { CreateItem("For motion graphics", PlanColumnKind.Graphic), CreateItem("For pictures and videos", PlanColumnKind.Picture) } };
            grid.Children.Add(add.Col(vm.Columns.Count + 2));
            return grid;
        }

        private Button CreateColumnButton(PlanColumn column)
        {
            var button = Palette.CreateButton(column.Name + "  ⌄", "Rename, move or remove the column", () => { });
            button.Foreground = Palette.DimText;
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.Padding = new(2);

            var name = new TextBox { Text = column.Name, FontSize = 12, Width = 180 };
            var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            Button CreateCommand(string text, bool isEnabled, Action action)
            {
                var command = Palette.CreateButton(text, null, () =>
                {
                    flyout.Hide();
                    action();
                });
                command.HorizontalAlignment = HorizontalAlignment.Stretch;
                command.HorizontalContentAlignment = HorizontalAlignment.Left;
                command.IsEnabled = isEnabled;
                return command;
            }
            var index = vm.Columns.ToList().IndexOf(column);
            flyout.Content = new StackPanel { Spacing = 4 }.With(
                name,
                CreateCommand("Move left, above the others", index > 0, () => vm.MoveColumn(column, -1)),
                CreateCommand("Move right, below the others", index < vm.Columns.Count - 1, () => vm.MoveColumn(column, 1)),
                CreateCommand("Remove", vm.Columns.Count > 1, () => vm.RemoveColumn(column)));
            name.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                if (e.Key == Key.Escape) name.Text = column.Name;
                flyout.Hide();
                e.Handled = true;
            };
            flyout.Closed += (_, _) => vm.RenameColumn(column, name.Text ?? "");
            button.Flyout = flyout;
            return button;
        }

        #endregion

        #region Passages

        private Border CreateRow(PlanPassage passage)
        {
            var speech = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 16, 0), ClipToBounds = true }.With(
                new TextBlock { Text = passage.Text, FontSize = 13, Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
                CreateSpeech(passage));
            var grid = new Grid
            {
                ColumnDefinitions = CreateColumns(),
                Children =
                {
                    new TextBlock { Text = $"{passage.Number}", FontSize = 12, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center }.Col(0),
                    speech.Col(1),
                },
            };
            for (int i = 0; i < vm.Columns.Count; i++) grid.Children.Add(CreateCell(passage, vm.Columns[i]).Col(i + 2));
            return CreateBorder(passage, grid, new(8, 7));
        }

        private Border CreateCard(PlanPassage passage)
        {
            var cells = new WrapPanel { ItemSpacing = 6 };
            cells.Children.AddRange(vm.Columns.Select(x => CreateCell(passage, x)));
            var card = CreateBorder(passage, new StackPanel { Spacing = 6 }.With(
                cells,
                new TextBlock { Text = $"{passage.Number}  {passage.Text}", FontSize = 12, Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap, Height = 48, TextTrimming = TextTrimming.CharacterEllipsis },
                CreateSpeech(passage)), new(8));
            card.Width = 258;
            card.Margin = new(4);
            return card;
        }

        private Border CreateBorder(PlanPassage passage, Control child, Thickness padding)
        {
            var border = new Border { Child = child, Padding = padding, CornerRadius = new(4) };
            border.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) vm.Select(passage, null);
            };
            updates.Add(() => border.Background = vm.SelectedPassage?.Number == passage.Number ? Palette.Selected : isCards ? Palette.Background : Brushes.Transparent);
            return border;
        }

        private PlanCell CreateCell(PlanPassage passage, PlanColumn column)
        {
            var cell = new PlanCell(main, passage, column, isCards);
            updates.Add(cell.Update);
            return cell;
        }

        private StackPanel CreateSpeech(PlanPassage passage)
        {
            var result = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Height = 16 };
            TextBlock CreateText(string text) => new() { Text = text, FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center };
            var length = VideoTexts.GetDuration(TimeSpan.FromSeconds(passage.Length));
            if (passage.Take is not Take take) return result.With(CreateText($"Not recorded yet, about {length}"));

            var image = new Image { Width = 130, Height = 16 };
            var error = CreateText("");
            error.Foreground = Palette.Error;
            object? shownWaveform = null;
            updates.Add(() =>
            {
                var file = main.Media.Get(take.Path);
                error.Text = file.Error;
                if (file.Waveform is not { Progress: >= 1 } waveform || waveform == shownWaveform) return;
                shownWaveform = waveform;
                image.Source = new WaveformImage(waveform, new Size(130, 16), (take.Start, take.End));
            });
            return result.With(image, CreateText(length), error);
        }

        #endregion
    }
}
