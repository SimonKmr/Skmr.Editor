using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Files;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views.Soundbooth
{
    /// <summary>The passages of the script to the left, the selected one to read it aloud in the middle, and its takes to the right</summary>
    internal class SoundboothControl : UserControl
    {
        private const string DefaultMicrophone = "Default microphone";

        private readonly MainViewModel main;
        private readonly SoundboothViewModel vm;
        private readonly Func<Task<bool>> save;

        // Its repetitions would complete one take after the other
        private Key? heldKey;

        /// <param name="save">Saves the project, false if the user does not want to</param>
        public SoundboothControl(MainViewModel main, Func<Task<bool>> save)
        {
            (this.main, vm, this.save) = (main, main.Soundbooth, save);

            Background = Palette.Border;
            Focusable = false;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("331,1,*,1,340"),
                Children =
                {
                    new PassageList(vm).Col(0),
                    new Grid
                    {
                        RowDefinitions = new RowDefinitions("42,*,1,128"),
                        Children = { CreateMicrophoneBar().Row(0), CreateReader().Row(1), CreateRecorder().Row(3) },
                    }.Col(2),
                    new Grid
                    {
                        RowDefinitions = new RowDefinitions("*,1,Auto"),
                        Background = Palette.Background,
                        Children = { new TakeList(vm).Row(0), new Border { Background = Palette.Border }.Row(1), CreateVideoPanel().Row(2) },
                    }.Col(4),
                },
            };

            AttachedToVisualTree += (_, _) =>
            {
                var window = TopLevel.GetTopLevel(this)!;
                window.AddHandler(KeyUpEvent, (_, _) => heldKey = null, RoutingStrategies.Tunnel);
                if (window is Window { } w) w.Deactivated += (_, _) => heldKey = null;
            };
            // Otherwise the keys would still belong to the text box
            PointerPressed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
        }

        #region Parts

        private Border CreateMicrophoneBar()
        {
            var list = Palette.CreateComboBox();
            list.Width = 230;
            list.Height = 24;
            list.VerticalAlignment = VerticalAlignment.Center;
            var isUpdating = false;
            void Update()
            {
                isUpdating = true;
                string[] names = [DefaultMicrophone, .. vm.Microphones];
                if (list.ItemsSource is not string[] old || !old.SequenceEqual(names)) list.ItemsSource = names;
                list.SelectedIndex = vm.Microphone is null ? 0 : Array.IndexOf(names, vm.Microphone, 1);
                list.IsEnabled = !vm.IsRecording;
                isUpdating = false;
            }
            list.SelectionChanged += (_, _) =>
            {
                if (!isUpdating && list.SelectedIndex >= 0) vm.SelectMicrophone(list.SelectedIndex == 0 ? null : (string)list.SelectedItem!);
            };
            // Another one can have been connected
            list.DropDownOpened += (_, _) =>
            {
                vm.RefreshMicrophones();
                Update();
            };
            list.DropDownClosed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            vm.Changed += Update;
            Update();

            return new Border
            {
                Background = Palette.Background,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new(14, 0) }.With(CreateLabel("Microphone"), list, new LevelMeter(vm)),
            };
        }

        private Panel CreateReader()
        {
            var place = new TextBlock { FontSize = 13, Foreground = Palette.DimText, Margin = new(0, 0, 0, 20) };
            var current = new TextBlock { FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
            var next = new TextBlock { FontSize = 19, LineHeight = 30, Foreground = Palette.WithAlpha(100), TextWrapping = TextWrapping.Wrap, Margin = new(0, 48, 0, 0) };
            var text = new StackPanel { MaxWidth = 760, Margin = new(40, 72, 40, 40), Children = { place, current, next } };
            var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = text };
            var hint = new TextBlock
            {
                Text = "The passages of the script appear here. Choose a script in Files, or write one there.",
                FontSize = 12,
                Foreground = Palette.DimText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            string? shown = null;
            void Update()
            {
                text.IsVisible = vm.Selected is not null;
                hint.IsVisible = !text.IsVisible;
                if (vm.Selected is not Passage passage) return;
                place.Text = $"{(passage.Section == "" ? "" : passage.Section + "  ·  ")}Passage {passage.Number} of {vm.Passages.Count}";
                current.Text = passage.Text;
                // Scrolling is not possible while speaking
                current.FontSize = passage.Text.Length switch { < 260 => 36, < 520 => 28, _ => 21 };
                current.LineHeight = Math.Round(current.FontSize * 1.45);
                next.Text = vm.Next?.Text;
                if (shown != place.Text) scroll.Offset = default;
                shown = place.Text;
            }
            vm.Changed += Update;
            Update();
            return new Panel { Background = Palette.Track, Children = { scroll, hint } };
        }

        private Border CreateRecorder()
        {
            var icon = new Border { Background = Palette.Error, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var record = new Border
            {
                Width = 46,
                Height = 46,
                CornerRadius = new(23),
                BorderThickness = new Thickness(2),
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = icon,
            };
            record.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(record).Properties.IsLeftButtonPressed) return;
                if (vm.IsRecording) vm.Stop();
                else Record();
            };
            var play = Palette.CreateButton("▶", "Play or stop (Space)", TogglePlaying);
            play.Width = play.Height = 32;
            play.Background = Palette.Item;
            play.VerticalContentAlignment = VerticalAlignment.Center;
            play.Margin = new(14, 0, 0, 0);
            var time = new TextBlock { FontSize = 20, Foreground = Palette.Text, Width = 70, Margin = new(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var strip = new TakeStrip(vm, canTrim: true) { Height = 40 };
            var problem = new TextBlock { FontSize = 12, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var hints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
            var note = CreateLabel("");
            note.HorizontalAlignment = HorizontalAlignment.Right;

            void UpdateProgress()
            {
                var take = vm.Selected?.Take;
                var seconds = vm.IsRecording ? vm.RecordedLength.TotalSeconds
                    : vm.Playing is not null ? vm.PlayPosition - vm.Playing.Start : take?.UsedLength ?? 0;
                // It counts whole seconds that have passed, the length of a take is rounded as in the lists
                time.Text = VideoTexts.GetDuration(TimeSpan.FromSeconds(vm.IsRecording || vm.Playing is not null ? Math.Floor(seconds) : seconds));
                time.Foreground = vm.IsStarting ? Palette.DimText : Palette.Text;
                note.Text = vm.IsStarting ? "Starting the microphone…" : take is not null && !vm.IsRecording ? "Silence at both ends is cut off" : "";
                strip.InvalidateVisual();
            }
            void Update()
            {
                var take = vm.Selected?.Take;
                var isPossible = vm.Selected is not null;
                record.Opacity = isPossible ? 1 : 0.4;
                record.IsHitTestVisible = isPossible;
                record.BorderBrush = vm.IsRecording ? Palette.Error : Palette.DimText;
                ToolTip.SetTip(record, vm.IsRecording ? "Stop (Space)" : "Record (R)");
                icon.Width = icon.Height = vm.IsRecording ? 16 : 20;
                icon.CornerRadius = new(vm.IsRecording ? 3 : 10);
                play.IsVisible = take is not null && !vm.IsRecording;
                play.Content = vm.Playing is null ? "▶" : "■";
                strip.Take = vm.IsRecording ? null : take;
                strip.IsVisible = vm.IsRecording || take is not null;

                problem.Text = vm.Error;
                hints.Children.Clear();
                if (vm.IsRecording)
                {
                    hints.With(CreateHint("Stop", "Space"), CreateHint("Start again", "R"));
                    if (vm.Next is not null) hints.With(CreateHint("Keep and record the next one", "Enter"));
                }
                else if (isPossible)
                {
                    if (take is not null) hints.With(CreateHint("Play", "Space"));
                    hints.With(CreateHint(take is null ? "Record" : "Record another take", "R"), CreateHint("Other passage", "↑", "↓"));
                }
                UpdateProgress();
            }
            vm.Changed += Update;
            vm.Progressed += UpdateProgress;
            Update();

            return new Border
            {
                Background = Palette.Background,
                Padding = new Thickness(16, 12, 20, 8),
                Child = new Grid
                {
                    RowDefinitions = new RowDefinitions("46,34,*"),
                    ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"),
                    Children =
                    {
                        record.Row(0).Col(0), play.Row(0).Col(1), time.Row(0).Col(2), strip.Row(0).Col(3),
                        new Panel { Margin = new(0, 8, 0, 0), Children = { hints, note } }.Row(1).ColSpan(4),
                        problem.Row(2).ColSpan(4),
                    },
                },
            };
        }

        private Border CreateVideoPanel()
        {
            var recorded = new TextBlock { FontSize = 12, Foreground = Palette.Text };
            var pause = new NumberBox { Minimum = 0, Maximum = SoundboothViewModel.MaximumPause, Step = 0.02, Value = vm.Pause, Width = 64 };
            pause.ValueChanged += x => vm.Pause = x;
            ToolTip.SetTip(pause, "In seconds");
            var graphics = new CheckBox { IsChecked = vm.PlacesGraphics, MinWidth = 0, Margin = new(0, -5), Focusable = false };
            graphics.IsCheckedChanged += (_, _) => vm.PlacesGraphics = graphics.IsChecked == true;
            ToolTip.SetTip(graphics, "They begin together with the passage that follows them in the script");

            var add = Palette.CreateButton("Add to Nonlinear Editor", "Adds the used takes one after the other, beginning at the playhead", () =>
            {
                TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
                main.AddRecordings();
            });
            add.Background = Palette.Accent;
            add.Foreground = Palette.Track;
            add.FontWeight = FontWeight.SemiBold;
            add.Height = 30;
            add.Margin = new(0, 6, 0, 0);
            add.HorizontalAlignment = HorizontalAlignment.Stretch;
            add.VerticalContentAlignment = VerticalAlignment.Center;

            static Grid CreateRow(string label, Control value) => new()
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Height = 24,
                Children = { CreateLabel(label).Col(0), value.VerticalAlignment(VerticalAlignment.Center).Col(1) },
            };
            void Update()
            {
                var takes = vm.Passages.Select(x => x.Take).Where(x => x is not null).ToArray();
                recorded.Text = takes.Length == 0 ? "Nothing yet" : $"{takes.Length} {(takes.Length == 1 ? "passage" : "passages")}, {VideoTexts.GetDuration(TimeSpan.FromSeconds(takes.Sum(x => x!.UsedLength)))}";
                add.IsEnabled = takes.Length > 0 && !vm.IsRecording;
            }
            vm.Changed += Update;
            Update();

            var title = Palette.CreateTitle("Into the video");
            title.Margin = new(0, 0, 0, 4);
            return new Border
            {
                Padding = new Thickness(12, 14),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children = { title, CreateRow("Recorded", recorded), CreateRow("Pause between passages", pause), CreateRow("Place motion graphics as well", graphics), add },
                },
            };
        }

        private static TextBlock CreateLabel(string text) => new() { Text = text, FontSize = 12, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center };

        private static StackPanel CreateHint(string text, params string[] keys)
        {
            var result = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var key in keys)
            {
                result.Children.Add(new Border
                {
                    BorderBrush = Palette.WithAlpha(60),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new(3),
                    Padding = new Thickness(6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = key, FontSize = 11, Foreground = Palette.Text },
                });
            }
            var label = CreateLabel(text);
            label.Margin = new(3, 0, 0, 0);
            result.Children.Add(label);
            return result;
        }

        #endregion

        private void TogglePlaying()
        {
            if ((vm.Playing ?? vm.Selected?.Take) is { } take) vm.TogglePlaying(take);
        }

        private async void Record()
        {
            if (vm.NeedsFile)
            {
                if (vm.Selected is null || TopLevel.GetTopLevel(this) is not Window window
                    || await Dialogs.Show(window, "Soundbooth", "The takes are saved in a folder next to the project. Please save the project first.", "Save…", "Cancel") != 0) return;
                // The recording does not begin on its own afterwards, nobody would be prepared
                await save();
                return;
            }
            vm.Record();
        }

        /// <returns>null if the key has no meaning here</returns>
        public Action? GetCommand(Key key)
        {
            Action? result = key switch
            {
                Key.Space when vm.IsRecording => vm.Stop,
                Key.Space => TogglePlaying,
                Key.R when vm.IsRecording => vm.Restart,
                Key.R => Record,
                Key.Enter when vm.IsRecording => vm.Continue,
                Key.Up => () => vm.SelectOther(-1),
                Key.Down => () => vm.SelectOther(1),
                _ => null,
            };
            if (result is null || key is Key.Up or Key.Down) return result;
            if (heldKey == key) return () => { };
            heldKey = key;
            return result;
        }
    }
}
