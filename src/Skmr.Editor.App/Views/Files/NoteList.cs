using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Threading;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Timeline.Notes;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Views.Files
{
    /// <summary>The markers and segments of the opened file. The selected one can be edited below its row.</summary>
    internal class NoteList : StackPanel
    {
        private readonly NotesViewModel vm;
        private readonly List<Row> rows = [];
        private readonly Editor editor;
        private readonly TextBlock hint = new() { FontSize = 11, Foreground = Palette.DimText, Margin = new(12, 2, 8, 2), TextWrapping = TextWrapping.Wrap, Text = "M adds a marker at the playhead. I and O are the beginning and the end of a segment." };
        private int selected = -1;
        private bool isUpdating;
        private bool isOutdated;

        public NoteList(NotesViewModel vm)
        {
            this.vm = vm;
            editor = new Editor(vm);
            vm.OpenedChanged += Update;
            vm.SelectionChanged += Update;
            vm.NameRequested += () => Dispatcher.UIThread.Post(() =>
            {
                // Every page has its own list
                if (IsEffectivelyVisible && vm.Selected is not null) editor.FocusName();
            }, DispatcherPriority.Loaded);
            Update();
        }

        private void Update()
        {
            // Removing a text box completes its input, which changes the notes again
            isOutdated = true;
            if (isUpdating) return;
            isUpdating = true;
            while (isOutdated)
            {
                isOutdated = false;
                UpdateRows();
            }
            isUpdating = false;
        }

        private void UpdateRows()
        {
            var times = vm.Opened.Times;
            var index = vm.Selected is null ? -1 : times.ToList().FindIndex(x => ReferenceEquals(x, vm.Selected));
            // The text box keeps its focus if only values changed
            if (rows.Count != times.Count || index != selected || Children.Count == 0)
            {
                Children.Clear();
                while (rows.Count > times.Count) rows.RemoveAt(rows.Count - 1);
                while (rows.Count < times.Count) rows.Add(new Row(vm));
                for (int i = 0; i < rows.Count; i++)
                {
                    Children.Add(rows[i]);
                    if (i == index) Children.Add(editor);
                }
                if (rows.Count == 0) Children.Add(hint);
                selected = index;
            }
            for (int i = 0; i < rows.Count; i++) rows[i].Show(times[i], i == index);
            editor.Update();
        }

        private class Row : Border
        {
            private readonly Border color = new() { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
            private readonly TextBlock name = new() { FontSize = 12, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(8, 0) };
            private readonly TextBlock time = new() { FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center };
            private TimeNote? note;

            public Row(NotesViewModel vm)
            {
                Padding = new(12, 3, 8, 3);
                Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { color.Col(0), name.Col(1), time.Col(2) } };
                PointerPressed += (_, e) =>
                {
                    if (note is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                    // Completes the input of the previous one
                    TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
                    vm.Select(note);
                    vm.GoTo(note);
                    e.Handled = true;
                };
            }

            public void Show(TimeNote value, bool isSelected)
            {
                note = value;
                color.Background = NoteColors.Get(value.Color);
                // Markers are round
                color.CornerRadius = new(value.IsSegment ? 2 : 5);
                name.Text = value.Name;
                time.Text = NoteTexts.GetTime(value);
                Background = isSelected ? Palette.Selected : Brushes.Transparent;
                ToolTip.SetTip(this, value.Text == "" ? null : value.Text);
            }
        }

        /// <summary>Name, color and explanation of the selected one</summary>
        private class Editor : Border
        {
            private readonly NotesViewModel vm;
            private readonly TextBox name = TagEditor.CreateBox("Name");
            private readonly TextBox text = TagEditor.CreateBox("Notes");
            private readonly WrapPanel suggestions = new() { IsVisible = false };
            private readonly Dictionary<NoteColor, Border> colors = [];

            // The boxes belong to it until their input is complete
            private TimeNote? shown;
            private bool isUpdating;

            public Editor(NotesViewModel vm)
            {
                this.vm = vm;
                Background = Palette.Selected;
                Padding = new(12, 2, 8, 8);
                name.HorizontalAlignment = text.HorizontalAlignment = HorizontalAlignment.Stretch;
                text.AcceptsReturn = true;
                text.TextWrapping = TextWrapping.Wrap;
                text.FontSize = 11;
                text.MinHeight = 40;
                text.MaxHeight = 120;

                var palette = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                foreach (var color in Enum.GetValues<NoteColor>())
                {
                    var button = new Border { Width = 16, Height = 16, CornerRadius = new(8), BorderThickness = new(2), Background = NoteColors.Get(color) };
                    button.PointerPressed += (_, e) =>
                    {
                        e.Handled = true;
                        if (vm.Selected is not { } note) return;
                        vm.Change(note, note with { Color = color });
                        vm.Commit();
                    };
                    colors.Add(color, button);
                    palette.Children.Add(button);
                }
                var delete = Palette.CreateButton("Delete", null, () =>
                {
                    if (vm.Selected is { } note) vm.Delete(note);
                });
                delete.FontSize = 11;
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children = { name, suggestions, new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { palette.Col(0), delete.Col(1) } }, text },
                };

                // Before the box, which would add a line
                name.AddHandler(KeyDownEvent, (_, e) => OnKey(e, name, shown?.Name, e.Key == Key.Enter), RoutingStrategies.Tunnel);
                text.AddHandler(KeyDownEvent, (_, e) => OnKey(e, text, shown?.Text, e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control), RoutingStrategies.Tunnel);
                name.TextChanged += (_, _) => UpdateSuggestions();
                name.GotFocus += (_, _) => UpdateSuggestions();
                name.LostFocus += (_, _) =>
                {
                    CompleteName();
                    UpdateSuggestions();
                };
                text.LostFocus += (_, _) => CompleteText();
            }

            private void OnKey(KeyEventArgs e, TextBox box, string? original, bool isCompleted)
            {
                if (!isCompleted && e.Key != Key.Escape) return;
                if (!isCompleted) box.Text = original;
                e.Handled = true;
                TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            }

            private void CompleteName()
            {
                if (isUpdating || shown is null) return;
                vm.Rename(shown, name.Text ?? "");
                // It was empty
                if (vm.Selected is { } note) name.Text = note.Name;
            }

            private void CompleteText()
            {
                if (isUpdating || shown is null || (text.Text ?? "") == shown.Text) return;
                vm.Change(shown, shown with { Text = text.Text ?? "" });
                vm.Commit();
            }

            private void UpdateSuggestions()
            {
                var typed = (name.Text ?? "").Trim();
                // The name of a new one is only an example
                if (typed == shown?.Name) typed = "";
                var names = !name.IsFocused || shown is null ? [] : vm.GetAllNames(shown.IsSegment).Where(x => x != shown.Name && x.Contains(typed, StringComparison.CurrentCultureIgnoreCase));
                TagEditor.ShowSuggestions(suggestions, names, x =>
                {
                    name.Text = x;
                    TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
                });
            }

            public void Update()
            {
                var old = shown;
                shown = vm.Selected;
                if (shown is null) return;
                isUpdating = true;
                // What is typed at the moment stays
                if (!name.IsFocused || old?.Name != shown.Name) name.Text = shown.Name;
                if (!text.IsFocused || old?.Text != shown.Text) text.Text = shown.Text;
                name.IsEnabled = text.IsEnabled = vm.CanEdit;
                foreach (var (color, button) in colors) button.BorderBrush = color == shown.Color ? Palette.Text : Brushes.Transparent;
                isUpdating = false;
            }

            public void FocusName()
            {
                name.Focus();
                name.SelectAll();
                name.BringIntoView();
            }
        }
    }
}
