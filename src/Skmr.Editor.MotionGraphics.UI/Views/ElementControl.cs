using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Shows the composition and all properties of the selected layer.</summary>
    internal class ElementControl : UserControl
    {
        private readonly MainViewModel vm;
        private readonly StackPanel panel = new() { Margin = new(0, 0, 0, 8) };
        private readonly List<Action> refreshActions = [];
        private Layer? shown;

        public ElementControl(MainViewModel vm)
        {
            this.vm = vm;
            Background = Palette.Background;
            Content = new ScrollViewer { Content = panel };

            vm.Changed += change =>
            {
                if (change.HasFlag(Change.Structure) || shown != vm.SelectedLayer) Rebuild();
                else foreach (var refresh in refreshActions) refresh();
            };
            Rebuild();
        }

        private void Rebuild()
        {
            panel.Children.Clear();
            refreshActions.Clear();
            shown = vm.SelectedLayer;

            AddProject();
            if (shown is null) return;

            AddTitle(shown.Name == shown.Type ? shown.Name : $"{shown.Name} ({shown.Type})");
            foreach (var property in shown.Properties)
            {
                switch (property)
                {
                    case AnimatedProperty animated: AddAnimated(animated); break;
                    case ListProperty list: AddList(list); break;
                    case SettingProperty setting: AddRow(setting.Name, CreateSetting(setting)); break;
                }
            }
        }

        private void AddTitle(string text) => panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.Text,
            Margin = new(8, 10, 8, 4),
        });

        private void AddRow(string name, Control editor)
        {
            editor.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(editor, Dock.Right);
            panel.Children.Add(new DockPanel
            {
                Margin = new(8, 2),
                MinHeight = 22,
                Children =
                {
                    editor,
                    new TextBlock { Text = name, FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center },
                },
            });
        }

        private void AddProject()
        {
            AddTitle("Composition");
            var project = vm.Project;

            NumberBox Create(int value, int maximum) => new() { Width = 60, IsInteger = true, Minimum = 1, Maximum = maximum, Value = value };
            var width = Create(project.Width, Project.MaximumSize);
            var height = Create(project.Height, Project.MaximumSize);
            var fps = Create(project.Fps, 1000);
            var length = Create(project.Length, Project.MaximumLength);

            foreach (var box in new[] { width, height, fps, length })
            {
                box.Completed += () =>
                {
                    if ((project.Width, project.Height, project.Fps, project.Length) == ((int)width.Value, (int)height.Value, (int)fps.Value, (int)length.Value)) return;
                    vm.SetFormat((int)width.Value, (int)height.Value, (int)fps.Value, (int)length.Value);
                };
            }

            AddRow("Size", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Children = { width, height } });
            AddRow("Frames per second", fps);
            AddRow("Length in frames", length);
        }

        private void AddAnimated(AnimatedProperty property)
        {
            var stopwatch = Palette.CreateButton("◷", "Animate this property", () => vm.ToggleAnimation(property));
            var editor = new ValueEditor(vm, property, isCompact: false);
            AddRow(property.Name, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { editor, stopwatch } });
            refreshActions.Add(() =>
            {
                stopwatch.Foreground = property.IsAnimated ? Palette.Accent : Palette.DimText;
                editor.Refresh();
            });
            refreshActions[^1]();
        }

        private void AddList(ListProperty list)
        {
            foreach (var item in list.Items) AddAnimated(item);

            void Resize(int count)
            {
                list.Resize(count);
                vm.Commit();
                vm.Notify(Change.Values | Change.Structure);
            }

            var remove = Palette.CreateButton("−", "Remove the last one", () => Resize(list.Items.Count - 1));
            remove.IsEnabled = list.Items.Count > ListProperty.MinimumCount;
            var add = Palette.CreateButton("+", "Add another one", () => Resize(list.Items.Count + 1));
            AddRow($"Number of {list.Name}", new StackPanel { Orientation = Orientation.Horizontal, Children = { remove, add } });
        }

        #region Settings

        private Control CreateSetting(SettingProperty setting)
        {
            void Set(object? value)
            {
                setting.Value = value;
                vm.Notify(Change.Values);
            }

            void SetAndCommit(object? value)
            {
                if (Equals(setting.Value, value)) return;
                Set(value);
                vm.Commit();
            }

            var type = Nullable.GetUnderlyingType(setting.Type) ?? setting.Type;

            if (type.IsEnum)
            {
                var box = new ComboBox
                {
                    ItemsSource = Enum.GetValues(type),
                    SelectedItem = setting.Value,
                    FontSize = 11,
                    MinHeight = 0,
                    Height = 22,
                    Padding = new(6, 0),
                    Width = 123,
                };
                box.SelectionChanged += (_, _) => SetAndCommit(box.SelectedItem);
                return box;
            }

            if (type == typeof(bool))
            {
                var box = new CheckBox { IsChecked = setting.Value as bool?, MinWidth = 0, Margin = new(0, -5), Focusable = false };
                box.IsCheckedChanged += (_, _) => SetAndCommit(box.IsChecked == true);
                return box;
            }

            if (type == typeof(float))
            {
                var box = new NumberBox { Width = 60, Minimum = 0, Value = System.Convert.ToDouble(setting.Value) };
                box.ValueChanged += x => Set((float)x);
                box.Completed += vm.Commit;
                return box;
            }

            if (type == typeof(RGBA))
            {
                var color = (RGBA)setting.Value!;
                var box = new ColorBox { Value = [color.r, color.g, color.b, color.a] };
                box.ValueChanged += x => Set(new RGBA((byte)x[0], (byte)x[1], (byte)x[2], (byte)x[3]));
                box.Completed += vm.Commit;
                return box;
            }

            return CreateText(setting, Set);
        }

        private Control CreateText(SettingProperty setting, Action<object?> set)
        {
            var isFile = setting.Name is "FontFile" or "ImagePath";
            var box = new TextBox
            {
                Text = setting.Value as string,
                FontSize = 11,
                MinHeight = 0,
                Height = 22,
                Width = isFile ? 190 : 230,
                Padding = new(5, 1),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            box.TextChanged += (_, _) =>
            {
                // Files are only opened when the path is complete
                if (!isFile && box.Text != setting.Value as string) set(box.Text ?? "");
            };

            void Apply()
            {
                if ((box.Text ?? "") != setting.Value as string) set(box.Text ?? "");
                vm.Commit();
            }
            box.LostFocus += (_, _) => Apply();
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) Apply();
            };
            if (!isFile) return box;

            var browse = Palette.CreateButton("…", "Choose a file", async () =>
            {
                var filter = setting.Name == "ImagePath"
                    ? new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif"] }
                    : new FilePickerFileType("Fonts") { Patterns = ["*.ttf", "*.otf", "*.ttc"] };
                var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [filter] });
                if (files.Count == 0 || files[0].TryGetLocalPath() is not string path) return;
                box.Text = path;
                Apply();
            });
            browse.Background = Palette.Item;
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { box, browse } };
        }

        #endregion
    }
}
