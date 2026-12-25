using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.App.Files;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.UI.Components;
using System.Linq;

namespace Skmr.Editor.App.Views.Files
{
    /// <summary>
    /// What the user wrote down about the opened file, and its metadata. The sections are next to each other if there is enough space, otherwise it can be scrolled.
    /// </summary>
    internal class DetailsView : UserControl
    {
        private const double SectionWidth = 290, NameWidth = 88;

        // Value of the row for which the menu was opened
        private string? clicked;

        /// <param name="isBelow">Whether it is below the page and as wide as it, or at the right side of a picture</param>
        /// <param name="playhead">null if the file has no markers and segments</param>
        public DetailsView(FileDetailsViewModel vm, NotesViewModel notes, bool isBelow, Playhead? playhead = null)
        {
            var sections = new WrapPanel { ItemWidth = SectionWidth, Margin = new(0, 0, 0, 12) };
            // They stay the same, because something can be typed in them
            var error = new TextBlock { FontSize = 11, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, Margin = new(12, 4, 8, 4) };
            var tags = CreateSection("Tags", error, new TagEditor(notes));
            var times = CreateSection("Segments and markers", new NoteList(notes));
            if (playhead is not null) times.Children.Insert(1, NoteList.CreateButtons(notes, playhead));
            sections.Children.AddRange([tags, times]);
            void UpdateNotes()
            {
                tags.IsVisible = notes.Path is not null;
                times.IsVisible = notes.Path is not null && FileKinds.Get(notes.Path) is FileKind.Video or FileKind.Audio;
                error.Text = notes.Error;
                error.IsVisible = notes.Error is not null;
            }
            notes.OpenedChanged += UpdateNotes;
            UpdateNotes();

            var copy = new MenuItem { Header = "Copy" };
            copy.Click += async (_, _) =>
            {
                if (clicked is string value && TopLevel.GetTopLevel(this)?.Clipboard is IClipboard clipboard) await clipboard.SetTextAsync(value);
            };
            var menu = new ContextMenu { Items = { copy } };
            menu.Opening += (_, e) => e.Cancel = clicked is null;
            var border = new Border
            {
                Background = Palette.Background,
                BorderBrush = Palette.Border,
                BorderThickness = isBelow ? new(0, 1, 0, 0) : new(1, 0, 0, 0),
                Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sections },
                ContextMenu = menu,
            };
            if (isBelow) Height = 240;
            else Width = SectionWidth + 14; // the scroll bar is next to the text
            Content = border;
            AddHandler(ContextRequestedEvent, (_, _) => clicked = null, RoutingStrategies.Tunnel);

            void Update()
            {
                IsVisible = vm.IsVisible;
                // It would close without the row. Opening it completes an input, which can change the values
                if (menu.IsOpen && vm.IsVisible) return;
                sections.Children.RemoveRange(2, sections.Children.Count - 2);
                if (!vm.IsVisible) return;
                if (vm.Sections is null) sections.Children.Add(new TextBlock { Text = "Loading…", FontSize = 11, Foreground = Palette.DimText, Margin = new(12) });
                else foreach (var section in vm.Sections) sections.Children.Add(CreateSection(section));
            }
            vm.VisibilityChanged += Update;
            vm.SectionsChanged += Update;
            menu.Closed += (_, _) => Update();
            Update();
        }

        /// <summary>Shows or hides the details of all pages.</summary>
        public static Button CreateButton(FileDetailsViewModel vm)
        {
            var button = Palette.CreateButton("Details", "Tags and notes, and when and with what the file was recorded", vm.Toggle);
            button.Background = Palette.Item;
            void Update() => Palette.SetAccent(button, vm.IsVisible);
            vm.VisibilityChanged += Update;
            Update();
            return button;
        }

        private StackPanel CreateSection(DetailSection section) => CreateSection(section.Title, [.. section.Rows.Select(CreateRow)]);

        private static StackPanel CreateSection(string name, params Control[] content)
        {
            var title = Palette.CreateTitle(name);
            title.Margin = new(12, 12, 8, 4);
            var result = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { title } };
            result.Children.AddRange(content);
            return result;
        }

        private Grid CreateRow(DetailRow row)
        {
            var grid = new Grid
            {
                // Without a background only the text would react to the mouse
                Background = Brushes.Transparent,
                ColumnDefinitions = new ColumnDefinitions($"{NameWidth},*"),
                Children =
                {
                    new TextBlock { Text = row.Name, FontSize = 11, Foreground = Palette.DimText, Margin = new(12, 4, 0, 3) }.Col(0),
                    new TextBlock { Text = row.Value, FontSize = 12, Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap, Margin = new(12, 3, 8, 3) }.Col(1),
                },
            };
            grid.ContextRequested += (_, _) => clicked = row.Value;
            return grid;
        }
    }
}
