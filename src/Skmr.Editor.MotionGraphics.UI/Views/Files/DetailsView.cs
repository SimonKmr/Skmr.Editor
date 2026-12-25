using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;

namespace Skmr.Editor.MotionGraphics.UI.Views.Files
{
    /// <summary>
    /// The metadata of the opened file. The sections are next to each other if there is enough space, otherwise it can be scrolled.
    /// </summary>
    internal class DetailsView : UserControl
    {
        private const double SectionWidth = 290, NameWidth = 88;

        /// <param name="isBelow">Whether it is below the page and as wide as it, or at the right side of a picture</param>
        public DetailsView(FileDetailsViewModel vm, bool isBelow)
        {
            var sections = new WrapPanel { ItemWidth = SectionWidth, Margin = new(0, 0, 0, 12) };
            var border = new Border
            {
                Background = Palette.Background,
                BorderBrush = Palette.Border,
                BorderThickness = isBelow ? new(0, 1, 0, 0) : new(1, 0, 0, 0),
                Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sections },
            };
            if (isBelow) Height = 240;
            else Width = SectionWidth + 14; // the scroll bar is next to the text
            Content = border;

            void Update()
            {
                IsVisible = vm.IsVisible;
                sections.Children.Clear();
                if (!vm.IsVisible) return;
                if (vm.Sections is null) sections.Children.Add(new TextBlock { Text = "Loading…", FontSize = 11, Foreground = Palette.DimText, Margin = new(12) });
                else foreach (var section in vm.Sections) sections.Children.Add(CreateSection(section));
            }
            vm.VisibilityChanged += Update;
            vm.SectionsChanged += Update;
            Update();
        }

        /// <summary>Shows or hides the details of all pages.</summary>
        public static Button CreateButton(FileDetailsViewModel vm)
        {
            var button = Palette.CreateButton("Details", "Metadata of the file, for example when and with what it was recorded", vm.Toggle);
            button.Background = Palette.Item;
            void Update() => Palette.SetAccent(button, vm.IsVisible);
            vm.VisibilityChanged += Update;
            Update();
            return button;
        }

        private static StackPanel CreateSection(DetailSection section)
        {
            var title = Palette.CreateTitle(section.Title);
            title.Margin = new(12, 12, 8, 4);
            var result = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { title } };
            foreach (var row in section.Rows) result.Children.Add(CreateRow(row));
            return result;
        }

        private static Grid CreateRow(DetailRow row)
        {
            var copy = new MenuItem { Header = "Copy" };
            var grid = new Grid
            {
                // Without a background only the text would react to the mouse
                Background = Brushes.Transparent,
                ColumnDefinitions = new ColumnDefinitions($"{NameWidth},*"),
                ContextMenu = new ContextMenu { Items = { copy } },
                Children =
                {
                    new TextBlock { Text = row.Name, FontSize = 11, Foreground = Palette.DimText, Margin = new(12, 4, 0, 3) }.Col(0),
                    new TextBlock { Text = row.Value, FontSize = 12, Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap, Margin = new(12, 3, 8, 3) }.Col(1),
                },
            };
            copy.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(grid)?.Clipboard is IClipboard clipboard) await clipboard.SetTextAsync(row.Value);
            };
            return grid;
        }
    }
}
