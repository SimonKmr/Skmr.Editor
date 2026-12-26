using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Player;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Player;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>The example, the settings for the whole video, and the button that creates it</summary>
    internal class DirectorSettings : UserControl
    {
        private const string Custom = "Custom";

        private readonly DirectorViewModel vm;
        private readonly List<Action> updates = [];
        private bool isUpdating;

        public DirectorSettings(MainViewModel main)
        {
            vm = main.Director;
            var presets = Palette.CreateComboBox();
            presets.Width = double.NaN;
            presets.Height = 26;
            presets.FontSize = 12;
            presets.HorizontalAlignment = HorizontalAlignment.Stretch;
            presets.SelectionChanged += (_, _) =>
            {
                if (!isUpdating && presets.SelectedIndex >= 0 && presets.SelectedIndex < PlanSettings.Presets.Count) vm.SetSettings(PlanSettings.Presets[presets.SelectedIndex].Settings);
            };
            presets.DropDownClosed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            string[] names = [.. PlanSettings.Presets.Select(x => x.Name)];
            updates.Add(() =>
            {
                var index = PlanSettings.Presets.Select(x => x.Settings).ToList().IndexOf(vm.Settings);
                string[] items = index < 0 ? [.. names, Custom] : names;
                if (presets.ItemsSource is not string[] old || !old.SequenceEqual(items)) presets.ItemsSource = items;
                presets.SelectedIndex = index < 0 ? names.Length : index;
            });

            var create = Palette.CreateButton("Create video in Nonlinear Editor", "Replaces the clips of the video, this can be undone", async () =>
            {
                if (main.Document.Project.Main.Layers.Count > 0 && TopLevel.GetTopLevel(this) is Window window
                    && await Dialogs.Show(window, "Create video", "The video already has clips. Do you want to replace all of them?", "Replace", "Cancel") != 0) return;
                main.CreateVideo();
            });
            create.HorizontalAlignment = HorizontalAlignment.Stretch;
            create.Height = 32;
            create.VerticalContentAlignment = VerticalAlignment.Center;
            create.FontWeight = FontWeight.SemiBold;
            Palette.SetAccent(create);
            create.Margin = new(12, 8, 12, 12);
            updates.Add(() => create.IsEnabled = vm.CanCreateVideo);

            var plan = new StackPanel { Spacing = 3 }.With(
                new Grid { ColumnDefinitions = new ColumnDefinitions("60,*"), Children = { CreateText("Preset").Col(0), presets.Col(1) } },
                CreateSlider("Pause between passages", 0, PlanSettings.MaximumPause, 0.1, x => x.Pause, (x, value) => x with { Pause = value }),
                CreateSlider("Pause before a section", 0, PlanSettings.MaximumPause, 0.1, x => x.SectionPause, (x, value) => x with { SectionPause = value }),
                CreateSlider("Longest shot", PlanSettings.MinimumShot, PlanSettings.MaximumShot, 0.5, x => x.LongestShot, (x, value) => x with { LongestShot = value }),
                CreateCheckBox("Fill gaps with footage", x => x.FillsGaps, (x, value) => x with { FillsGaps = value }),
                CreateCheckBox("Lower music below speech", x => x.LowersMusic, (x, value) => x with { LowersMusic = value }));
            var variables = new RuleVariables(vm.Rules);
            var sections = new StackPanel { Margin = new(12, 8), Spacing = 3 }.With(plan, variables);
            // First what belongs to the visible panel, the other one can need scrolling
            main.PanelsChanged += () =>
            {
                var first = main.IsVisible(PanelIds.Rules) && !main.IsVisible(PanelIds.Plan) ? variables : (Control)plan;
                if (sections.Children[0] != first) sections.Children.Move(1, 0);
            };

            Background = Palette.Background;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*,Auto"),
                Children =
                {
                    new PlayerView(new CompositionPicture(vm.Example, vm.Playback)) { Height = 164 }.Row(0),
                    new ScrollViewer
                    {
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        Content = sections,
                    }.Row(1),
                    create.Row(2),
                },
            };
            vm.Changed += Update;
            Update();
        }

        private void Update()
        {
            isUpdating = true;
            foreach (var update in updates) update();
            isUpdating = false;
        }

        private static TextBlock CreateText(string text) => new() { Text = text, FontSize = 12, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center };

        private StackPanel CreateSlider(string name, double minimum, double maximum, double step, Func<PlanSettings, double> get, Func<PlanSettings, double, PlanSettings> set)
        {
            var value = CreateText("");
            value.Foreground = Palette.Text;
            var slider = new Slider
            {
                Minimum = minimum,
                Maximum = maximum,
                Focusable = false,
            };
            var isChanged = false;
            slider.PropertyChanged += (_, e) =>
            {
                if (e.Property != RangeBase.ValueProperty || isUpdating) return;
                var rounded = Math.Round(Math.Round(slider.Value / step) * step, 2);
                if (rounded == get(vm.Settings)) return;
                isChanged = true;
                vm.SetSettings(set(vm.Settings, rounded), isCompleted: false);
            };
            void Complete()
            {
                if (!isChanged) return;
                isChanged = false;
                vm.CompleteEdit();
            }
            slider.AddHandler(PointerReleasedEvent, (_, _) => Complete(), RoutingStrategies.Bubble, handledEventsToo: true);
            slider.AddHandler(PointerCaptureLostEvent, (_, _) => Complete(), RoutingStrategies.Bubble, handledEventsToo: true);
            updates.Add(() =>
            {
                slider.Value = get(vm.Settings);
                value.Text = string.Create(CultureInfo.InvariantCulture, $"{get(vm.Settings):0.##} s");
            });
            return new StackPanel().With(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { CreateText(name).Col(0), value.Col(1) } }, slider);
        }

        private Grid CreateCheckBox(string name, Func<PlanSettings, bool> get, Func<PlanSettings, bool, PlanSettings> set)
        {
            var box = new CheckBox { MinWidth = 0, Margin = new(0, -4), Focusable = false };
            box.IsCheckedChanged += (_, _) =>
            {
                if (!isUpdating) vm.SetSettings(set(vm.Settings, box.IsChecked == true));
            };
            updates.Add(() => box.IsChecked = get(vm.Settings));
            return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { CreateText(name).Col(0), box.Col(1) } };
        }
    }
}
