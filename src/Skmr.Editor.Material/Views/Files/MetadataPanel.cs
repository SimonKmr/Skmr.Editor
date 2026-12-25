using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components;
using System.Linq;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>
    /// The metadata of the opened file. The sections are next to each other if there is enough space, otherwise it can be scrolled.
    /// </summary>
    public class MetadataPanel : UserControl
    {
        private const double SectionWidth = 290, NameWidth = 88;

        // Value of the row for which the menu was opened
        private string? clicked;

        /// <summary>The scroll bar is next to the text</summary>
        public const double MinimumWidth = SectionWidth + 14;

        public MetadataPanel(FileDetailsViewModel vm)
        {
            var sections = new WrapPanel { ItemWidth = SectionWidth, Margin = new(0, 0, 0, 12) };
            var copy = new MenuItem { Header = "Copy" };
            copy.Click += async (_, _) =>
            {
                if (clicked is string value && TopLevel.GetTopLevel(this)?.Clipboard is IClipboard clipboard) await clipboard.SetTextAsync(value);
            };
            var menu = new ContextMenu { Items = { copy } };
            menu.Opening += (_, e) => e.Cancel = clicked is null;
            Content = new Border
            {
                Background = Palette.Background,
                Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sections },
                ContextMenu = menu,
            };
            AddHandler(ContextRequestedEvent, (_, _) => clicked = null, RoutingStrategies.Tunnel);

            void Update()
            {
                // It would close without the row
                if (menu.IsOpen && vm.IsVisible) return;
                sections.Children.Clear();
                if (!vm.IsVisible) return;
                if (vm.Sections is null) sections.Children.Add(new TextBlock { Text = "Loading…", FontSize = 11, Foreground = Palette.DimText, Margin = new(12) });
                else foreach (var section in vm.Sections) sections.Children.Add(CreateSection(section));
            }
            vm.VisibilityChanged += Update;
            vm.SectionsChanged += Update;
            menu.Closed += (_, _) => Update();
            Update();
        }

        private StackPanel CreateSection(DetailSection section) => CreateSection(section.Title, [.. section.Rows.Select(CreateRow)]);

        public static StackPanel CreateSection(string name, params Control[] content)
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
