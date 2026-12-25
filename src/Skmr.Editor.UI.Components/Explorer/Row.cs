using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;

namespace Skmr.Editor.UI.Components.Explorer
{
    /// <summary>The name of an item with an icon, or with a picture and its state</summary>
    internal class Row : Border
    {
        private readonly IExplorer explorer;
        private readonly IExplorerItem item;
        private readonly TextBlock name;
        private readonly Image image = new() { Stretch = Stretch.Uniform };
        private readonly TextBlock state = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly CheckBox check = new() { MinWidth = 0, MinHeight = 0, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button command;
        private bool isUpdating;
        private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, MinWidth = 0, Height = 3, MinHeight = 3 };

        /// <param name="item">Not a folder</param>
        public Row(IExplorer explorer, IExplorerItem item)
        {
            this.explorer = explorer;
            this.item = item;
            name = CreateName(item.Name);
            command = Palette.CreateButton("", null, () => item.GetDetails().Command?.Run());
            command.FontSize = 11;
            command.Foreground = Palette.Snap;
            check.IsCheckedChanged += (_, _) =>
            {
                if (!isUpdating) item.Check(check.IsChecked == true);
            };
            // The menu also belongs to the empty space next to the name
            Background = Brushes.Transparent;
            ContextMenu = Tile.CreateMenu(item);
            Child = item.HasPicture ? new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,64,*,Auto"),
                Margin = new(0, 2),
                Children =
                {
                    new Border { Width = 64, Height = 36, Background = Palette.Track, Child = image }.Col(1),
                    new StackPanel { Spacing = 2, Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { name, state, progress } }.Col(2),
                    check.Col(0),
                    command.Col(3),
                },
            } : new Grid { ColumnDefinitions = new ColumnDefinitions("22,*"), Children = { CreateIcon(item.Category!.Icon).Col(0), name.Col(1) } };
            Update();
        }

        // Rows are created and removed by the list
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            explorer.DetailsChanged += Update;
            Update();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            explorer.DetailsChanged -= Update;
        }

        private void Update()
        {
            var details = item.GetDetails();
            image.Source = details.Picture;
            isUpdating = true;
            var isChecked = item.IsChecked;
            check.IsVisible = isChecked is not null;
            check.IsChecked = isChecked;
            isUpdating = false;
            Opacity = isChecked == false ? 0.5 : 1;
            command.IsVisible = details.Command is not null;
            command.Content = details.Command?.Name;
            ToolTip.SetTip(command, details.Command?.ToolTip);
            state.Text = details.State;
            state.IsVisible = details.State is not null;
            state.Foreground = details.HasProblem ? Palette.Error : Palette.DimText;
            name.Foreground = details.HasProblem && !item.HasPicture ? Palette.Error : Palette.Text;
            progress.IsVisible = details.Progress is not null;
            progress.Value = details.Progress ?? 0;
            ToolTip.SetTip(this, details.ToolTip);
        }

        public static TextBlock CreateName(string text) => new()
        {
            Text = text,
            FontSize = 12,
            Foreground = Palette.Text,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        private static Viewbox CreateIcon(string icon) => new()
        {
            Width = 15,
            Height = 15,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new Path { Data = Geometry.Parse("M0,0 M20,20 " + icon), Width = 20, Height = 20, Stroke = Palette.DimText, StrokeThickness = 1.5 },
        };
    }
}
