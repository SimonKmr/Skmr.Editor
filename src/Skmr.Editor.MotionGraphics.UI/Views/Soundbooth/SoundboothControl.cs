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
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views.Soundbooth
{
    /// <summary>The passages of the script to the left, the selected one to read it aloud in the middle, and its takes to the right</summary>
    internal class SoundboothControl : UserControl
    {
        private const string DefaultMicrophone = "Default microphone";
        private const string NoWebcam = "Off";

        private readonly SoundboothViewModel vm;
        private readonly Func<Task<bool>> save;

        // Its repetitions would complete one take after the other
        private Key? heldKey;

        /// <param name="save">Saves the project, false if the user does not want to</param>
        public SoundboothControl(MainViewModel main, Func<Task<bool>> save)
        {
            (vm, this.save) = (main.Soundbooth, save);

            Background = Palette.Border;
            Focusable = false;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("331,1,*,1,340"),
                Children =
                {
                    new PassageList(main).Col(0),
                    new Grid
                    {
                        RowDefinitions = new RowDefinitions("Auto,*,1,128"),
                        Children = { CreateDeviceBar().Row(0), CreateReader().Row(1), CreateRecorder().Row(3) },
                    }.Col(2),
                    new TakeList(vm).Col(4),
                },
            };

            AttachedToVisualTree += (_, _) =>
            {
                var window = TopLevel.GetTopLevel(this)!;
                window.AddHandler(KeyUpEvent, (_, e) =>
                {
                    if (e.Key == heldKey) heldKey = null;
                }, RoutingStrategies.Tunnel);
                if (window is Window { } w) w.Deactivated += (_, _) => heldKey = null;
            };
            // Otherwise the keys would still belong to the text box
            PointerPressed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
        }

        #region Parts

        private Border CreateDeviceBar()
        {
            var microphones = CreateDeviceList(DefaultMicrophone, () => vm.Microphones, () => vm.Microphone, vm.SelectMicrophone, vm.RefreshMicrophones);
            var webcam = vm.Webcam;
            var webcams = CreateDeviceList(NoWebcam, () => webcam.Names, () => webcam.Selected, webcam.Select, webcam.Refresh);
            var toggle = Palette.CreateButton("", null, webcam.ToggleHidden);
            toggle.Background = Palette.Item;
            toggle.FontSize = 11;
            toggle.VerticalAlignment = VerticalAlignment.Center;
            void UpdateToggle()
            {
                // Also for the picture of a take that is played
                toggle.IsVisible = webcam.Selected is not null || vm.Selected?.Take?.Video is not null;
                toggle.Content = webcam.IsHidden ? "Show" : "Hide";
                ToolTip.SetTip(toggle, webcam.IsHidden ? "Shows the picture of the webcam" : "Hides the picture, the webcam still records");
            }
            vm.Changed += UpdateToggle;
            webcam.Changed += UpdateToggle;
            UpdateToggle();
            static StackPanel CreateGroup(params Control[] controls) => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Height = 42, Margin = new(14, 0, 0, 0) }.With(controls);
            return new Border
            {
                Background = Palette.Background,
                // The webcam moves to a second row in small windows
                Child = new WrapPanel { Children = { CreateGroup(CreateLabel("Microphone"), microphones, new LevelMeter(vm)), CreateGroup(CreateLabel("Webcam"), webcams, toggle) } },
            };
        }

        /// <param name="none">Name of the first entry, which selects null</param>
        private ComboBox CreateDeviceList(string none, Func<IReadOnlyList<string>> getNames, Func<string?> getSelected, Action<string?> select, Action refresh)
        {
            var list = Palette.CreateComboBox();
            list.Width = 180;
            list.Height = 24;
            list.VerticalAlignment = VerticalAlignment.Center;
            var isUpdating = false;
            void Update()
            {
                isUpdating = true;
                string[] names = [none, .. getNames()];
                if (list.ItemsSource is not string[] old || !old.SequenceEqual(names)) list.ItemsSource = names;
                list.SelectedIndex = getSelected() is string selected ? Array.IndexOf(names, selected, 1) : 0;
                list.IsEnabled = !vm.IsRecording;
                isUpdating = false;
            }
            list.SelectionChanged += (_, _) =>
            {
                if (!isUpdating && list.SelectedIndex >= 0) select(list.SelectedIndex == 0 ? null : (string)list.SelectedItem!);
            };
            // Another one can have been connected
            list.DropDownOpened += (_, _) =>
            {
                refresh();
                Update();
            };
            list.DropDownClosed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            vm.Changed += Update;
            vm.Webcam.Changed += Update;
            Update();
            return list;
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
                Text = "The passages of the script appear here. Choose a script to the left, or write one in Files.",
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

            // It must not cover the text that is read
            var webcam = new WebcamView(vm);
            void MakeSpace()
            {
                var height = webcam.IsVisible ? webcam.Height + webcam.Margin.Top : 0;
                scroll.Margin = webcam.VerticalAlignment == VerticalAlignment.Top ? new(0, height, 0, 0) : new(0, 0, 0, height);
            }
            webcam.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty || e.Property == VerticalAlignmentProperty) MakeSpace();
            };
            MakeSpace();
            return new Panel { Background = Palette.Track, Children = { scroll, hint, webcam } };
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
