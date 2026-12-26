using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.App.Views
{
    /// <summary>Small things that several panels need</summary>
    internal static class Parts
    {
        public static TextBlock CreateText(string? text = null, IBrush? color = null, double size = 12) => new()
        {
            Text = text,
            FontSize = size,
            Foreground = color ?? Palette.Text,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        /// <summary>Several lines, with the size of an explanation</summary>
        public static TextBlock CreateHint(string? text = null) => new() { Text = text, FontSize = 11, Foreground = Palette.DimText, TextWrapping = TextWrapping.Wrap };

        /// <summary>The most important button of a panel, as wide as the panel</summary>
        public static Button CreateMainButton(string text, string? toolTip, Action click)
        {
            var button = Palette.CreateButton(text, toolTip, click);
            Palette.SetAccent(button);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Padding = new(6, 4);
            return button;
        }

        /// <summary>Returns the keyboard after the choice, otherwise the arrow keys would change it instead of moving something else.</summary>
        public static ComboBox CreateBox()
        {
            var box = Palette.CreateComboBox();
            box.DropDownClosed += (_, _) => TopLevel.GetTopLevel(box)?.FocusManager?.ClearFocus();
            return box;
        }

        /// <returns>Runs the action only once for many changes that follow each other</returns>
        public static Action Collect(Action action)
        {
            var isWaiting = false;
            return () =>
            {
                if (isWaiting) return;
                isWaiting = true;
                Dispatcher.UIThread.Post(() =>
                {
                    isWaiting = false;
                    action();
                });
            };
        }

        /// <summary>For a kind of file that has no picture</summary>
        /// <param name="icon">Lines in a square with a size of 20</param>
        public static Viewbox CreateIcon(string icon, double size) => new()
        {
            Width = size,
            Height = size,
            Child = new Path { Data = Geometry.Parse("M0,0 M20,20 " + icon), Width = 20, Height = 20, Stroke = Palette.DimText, StrokeThickness = 1 },
        };

        /// <summary>Chooses the folder of the library, like the panel with all folders.</summary>
        public static ComboBox CreateFolderBox(LibraryViewModel library)
        {
            var box = CreateBox();
            box.Width = double.NaN;
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
            var isUpdating = false;
            IReadOnlyList<LibraryFolder>? shown = null;
            void Update()
            {
                isUpdating = true;
                if (shown != library.Folders)
                {
                    shown = library.Folders;
                    box.ItemsSource = shown.Select(x => new string(' ', x.Depth * 4) + x.Name).Prepend("All files").ToArray();
                }
                box.SelectedIndex = library.Folder is null ? 0 : shown.ToList().IndexOf(library.Folder) + 1;
                isUpdating = false;
            }
            box.SelectionChanged += (_, _) =>
            {
                if (!isUpdating && box.SelectedIndex >= 0) library.Choose(box.SelectedIndex == 0 ? null : library.Folders[box.SelectedIndex - 1]);
            };
            library.FoldersChanged += Update;
            library.FolderChanged += Update;
            Update();
            return box;
        }

        /// <summary>Chooses the profile of the current folder.</summary>
        public static ComboBox CreateProfileBox(ProfilesViewModel profiles)
        {
            var box = CreateBox();
            box.Width = double.NaN;
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
            var isUpdating = false;
            void Update()
            {
                isUpdating = true;
                box.ItemsSource = profiles.Choices.Select(x => x.Name).ToArray();
                box.SelectedIndex = profiles.Opened is { } opened ? profiles.Choices.ToList().IndexOf(opened) : -1;
                box.IsEnabled = profiles.Folder is not null;
                isUpdating = false;
            }
            box.SelectionChanged += (_, _) =>
            {
                if (!isUpdating && box.SelectedIndex >= 0) profiles.Choose(profiles.Choices[box.SelectedIndex]);
            };
            profiles.OpenedChanged += Update;
            Update();
            return box;
        }

        /// <returns>What can be done with a file in every list</returns>
        public static IEnumerable<(string Name, bool IsEnabled, Action Run)> GetCommands(MainViewModel vm, SourceFile file)
        {
            yield return ("Open in Review", true, () => vm.Review(file));
            if (file.Kind != FileKind.Video) yield break;
            var item = vm.Queue.Find(file.Path);
            if (item?.IsActive == true) yield return ("Cancel the analysis", true, () => vm.Queue.Cancel(item));
            else yield return (vm.Library.IsAnalyzed(file) ? "Analyze again" : "Analyze", true, () => vm.Queue.Analyze([file]));
        }
    }
}
