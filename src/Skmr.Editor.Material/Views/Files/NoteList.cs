using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Threading;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Timeline.Notes;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The markers and segments of the opened file. One of them can be edited in the place of its row, which is closed afterwards.</summary>
    public class NoteList : StackPanel
    {
        private readonly NotesViewModel vm;
        private readonly List<Row> rows = [];
        private readonly Editor editor;
        private readonly TextBlock hint = new() { FontSize = 11, Foreground = Palette.DimText, Margin = new(12, 2, 8, 2), TextWrapping = TextWrapping.Wrap, Text = "A marker is a single moment, a segment is a part of the file. Q adds a marker at the playhead. W begins a segment there, and ends it when it is pressed again." };
        private static readonly TimeSpan newLength = TimeSpan.FromSeconds(5);
        private int shown = -1;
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
                if (IsEffectivelyVisible && vm.Selected is not null) editor.FocusName();
            }, DispatcherPriority.Loaded);
            Update();
        }

        /// <summary>Add something at the playhead</summary>
        public static StackPanel CreateButtons(NotesViewModel vm, Playhead playhead)
        {
            var marker = Palette.CreateButton("+ Marker", "Adds a marker at the playhead (Q)", () => vm.AddMarker(playhead.GetTime()));
            var segment = Palette.CreateButton("", null, () =>
            {
                if (vm.Begin is not null)
                {
                    vm.ToggleSegment(playhead.GetTime());
                    return;
                }
                var length = playhead.GetFileLength();
                var end = playhead.GetTime() + newLength;
                // It is not known yet while the file is loading
                if (length > TimeSpan.Zero && end > length) end = length;
                var start = end - newLength;
                vm.AddSegment(start < TimeSpan.Zero ? TimeSpan.Zero : start, end);
            });
            foreach (var button in (Button[])[marker, segment])
            {
                button.Background = Palette.Item;
            }
            void Update()
            {
                marker.IsEnabled = segment.IsEnabled = vm.CanEdit;
                // It was begun with the key
                segment.Content = vm.Begin is null ? "+ Segment" : "End segment";
                ToolTip.SetTip(segment, vm.Begin is null ? $"Adds a segment of {newLength.TotalSeconds} seconds at the playhead. For another length, press W at its beginning and at its end"
                    : "Ends the segment at the playhead (W)");
            }
            vm.OpenedChanged += Update;
            Update();
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new(12, 0, 8, 4), Children = { marker, segment } };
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
            var edited = vm.IsEditing ? index : -1;
            // The text box keeps its focus if only values changed
            if (rows.Count != times.Count || edited != shown || Children.Count == 0)
            {
                Children.Clear();
                while (rows.Count > times.Count) rows.RemoveAt(rows.Count - 1);
                while (rows.Count < times.Count) rows.Add(new Row(vm));
                for (int i = 0; i < rows.Count; i++)
                {
                    Children.Add(rows[i]);
                    if (i == edited) Children.Add(editor);
                }
                if (rows.Count == 0) Children.Add(hint);
                shown = edited;
            }
            for (int i = 0; i < rows.Count; i++) rows[i].Show(times[i], i == index, i == edited);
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
                // Otherwise only the text would react to the mouse
                Background = Brushes.Transparent;
                Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { color.Col(0), name.Col(1), time.Col(2) } };
                PointerPressed += (_, e) =>
                {
                    if (note is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                    // Completes the input of the previous one
                    TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
                    vm.Select(note);
                    vm.GoTo(note);
                    vm.SetEditing(true);
                    e.Handled = true;
                };
            }

            public void Show(TimeNote value, bool isSelected, bool isEdited)
            {
                note = value;
                IsVisible = !isEdited;
                name.FontWeight = isSelected ? FontWeight.SemiBold : FontWeight.Normal;
                color.Background = NoteColors.Get(value.Color);
                // Markers are round
                color.CornerRadius = new(value.IsSegment ? 2 : 5);
                name.Text = value.Name;
                time.Text = NoteTexts.GetTime(value);
                ToolTip.SetTip(this, value.Text == "" ? null : value.Text);
            }
        }

        /// <summary>Name, color and explanation of the selected one</summary>
        private class Editor : Border
        {
            private readonly NotesViewModel vm;
            private readonly TextBox name = TagEditor.CreateBox("Name");
            private readonly TextBox text = TagEditor.CreateBox("Notes");
            private readonly TextBlock time = new() { FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
            private readonly WrapPanel suggestions = new() { IsVisible = false };
            private readonly Dictionary<NoteColor, Border> colors = [];

            // The boxes belong to it until their input is complete
            private TimeNote? shown;
            private bool isUpdating;

            public Editor(NotesViewModel vm)
            {
                this.vm = vm;
                // A line in the color of the note shows which one is selected
                BorderThickness = new(2, 0, 0, 0);
                Margin = new(12, 4, 8, 6);
                Padding = new(8, 0, 0, 0);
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
                var delete = Palette.CreateButton("Delete", "Deletes it (Delete or X)", () =>
                {
                    if (vm.Selected is { } note) vm.Delete(note);
                });
                var done = Palette.CreateButton("Done", "Closes it (Enter)", () => vm.SetEditing(false));
                delete.FontSize = done.FontSize = 11;
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children = { new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { name.Col(0), time.Col(1) } }, suggestions, new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children = { palette.Col(0), delete.Col(1), done.Col(2) } }, text },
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
                vm.SetEditing(false);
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
                time.Text = NoteTexts.GetTime(shown);
                BorderBrush = NoteColors.Get(shown.Color);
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
