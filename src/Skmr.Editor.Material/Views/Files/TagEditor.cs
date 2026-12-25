using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The tags of the opened file. Below them are the ones of other files while a new one is typed.</summary>
    internal class TagEditor : StackPanel
    {
        private const int MaximumSuggestions = 8;

        public TagEditor(NotesViewModel vm)
        {
            var tags = new WrapPanel();
            // Behind the last tag, in the same shape. The button becomes the text box
            var box = CreateBox("New tag");
            box.Width = 110;
            box.Height = 22;
            box.VerticalContentAlignment = VerticalAlignment.Center;
            box.Padding = new(8, 1);
            box.CornerRadius = new(10);
            box.Margin = new(0, 0, 6, 6);
            box.IsVisible = false;
            var suggestions = new WrapPanel { IsVisible = false };
            Margin = new(12, 0, 8, 0);
            var add = Palette.CreateButton("+ Tag", "Adds tags to this file, several ones are separated by commas", () => { });
            add.Click += (_, _) => ShowBox(true);
            add.Background = Palette.Item;
            add.CornerRadius = new(10);
            add.Height = 22;
            add.VerticalContentAlignment = VerticalAlignment.Center;
            add.Padding = new(8, 0);
            add.Margin = new(0, 0, 6, 6);
            tags.Children.AddRange([add, box]);
            Children.AddRange([tags, suggestions]);

            void ShowBox(bool isVisible)
            {
                add.IsVisible = !isVisible;
                box.IsVisible = isVisible;
                if (isVisible) box.Focus();
            }

            void Add()
            {
                var text = box.Text ?? "";
                box.Text = "";
                // Several ones can be typed at once
                foreach (var name in text.Split(',')) vm.AddTag(name);
            }
            void UpdateSuggestions()
            {
                var names = !box.IsFocused ? [] : vm.AllTags.Except(vm.Opened.Tags, FileNotes.NameComparer).Where(x => x.Contains((box.Text ?? "").Trim(), StringComparison.CurrentCultureIgnoreCase));
                ShowSuggestions(suggestions, names, name =>
                {
                    box.Text = "";
                    vm.AddTag(name);
                });
            }
            void Update()
            {
                // The text box keeps its focus
                tags.Children.RemoveRange(0, tags.Children.Count - 2);
                tags.Children.InsertRange(0, vm.Opened.Tags.Select(x => CreateTag(x, vm)));
                box.IsEnabled = add.IsEnabled = vm.CanEdit;
                UpdateSuggestions();
            }

            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) Add();
                else if (e.Key == Key.Escape)
                {
                    box.Text = "";
                    TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
                }
                else return;
                e.Handled = true;
            };
            box.TextChanged += (_, _) => UpdateSuggestions();
            box.GotFocus += (_, _) => UpdateSuggestions();
            box.LostFocus += (_, _) =>
            {
                Add();
                ShowBox(false);
                UpdateSuggestions();
            };
            vm.OpenedChanged += Update;
            vm.Changed += UpdateSuggestions;
            Update();
        }

        public static TextBox CreateBox(string? hint) => new() { Watermark = hint, FontSize = 12, MinHeight = 0, MinWidth = 0, Padding = new(6, 3), HorizontalAlignment = HorizontalAlignment.Left };

        /// <summary>Buttons with names, they do not take the focus of the text box.</summary>
        public static void ShowSuggestions(WrapPanel panel, IEnumerable<string> names, Action<string> choose)
        {
            panel.Children.Clear();
            foreach (var name in names.Take(MaximumSuggestions))
            {
                var button = Palette.CreateChip(name, null, () => choose(name));
                button.Foreground = Palette.DimText;
                panel.Children.Add(button);
            }
            panel.IsVisible = panel.Children.Count > 0;
        }

        private static Border CreateTag(string name, NotesViewModel vm)
        {
            var remove = Palette.CreateButton("×", "Remove the tag from this file", () => vm.RemoveTag(name));
            remove.Foreground = Palette.DimText;
            remove.Padding = new(4, 0);
            remove.MinWidth = 0;
            remove.IsEnabled = vm.CanEdit;
            return new Border
            {
                Background = Palette.Popup,
                CornerRadius = new(10),
                Padding = new(8, 1, 3, 1),
                Margin = new(0, 0, 6, 6),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 2,
                    Children = { new TextBlock { Text = name, FontSize = 12, Foreground = Palette.Text, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }, remove },
                },
            };
        }
    }
}
