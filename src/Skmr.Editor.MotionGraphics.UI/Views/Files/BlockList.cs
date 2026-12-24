using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views.Files
{
    /// <summary>The blocks of the script with what is made from them</summary>
    internal class BlockList : UserControl
    {
        private const int ThumbnailWidth = 96;
        private const int MaximumThumbnails = 500;

        private readonly ScriptBlocksViewModel vm;
        private readonly StackPanel list = new() { Spacing = 6, Margin = new(20, 8, 20, 40), MaxWidth = 900 };
        private readonly Dictionary<string, Task<Bitmap?>> thumbnails = [];

        public BlockList(ScriptBlocksViewModel vm)
        {
            this.vm = vm;
            var background = new Border { Background = Palette.Background, Child = list };
            // Shows the overview again
            background.PointerPressed += (_, e) =>
            {
                if (!e.Handled) vm.Select(null);
            };
            Content = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = background };
            vm.ItemsChanged += Update;
            vm.SelectionChanged += UpdateSelection;
            Update();
        }

        private void Update()
        {
            list.Children.Clear();
            foreach (var item in vm.Items) list.Children.Add(CreateRow(item));
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            foreach (var row in list.Children.OfType<Border>()) row.BorderBrush = Equals(row.Tag, vm.Selected) ? Palette.Accent : Brushes.Transparent;
        }

        private Border CreateRow(ScriptItem item)
        {
            var isHeading = item is HeadingItem;
            var tag = item switch
            {
                GraphicItem graphic => vm.GetTemplate(graphic)?.Name,
                PassageItem passage => $"Passage {passage.Number}",
                FileItem file => file.Kind.ToString(),
                _ => "Missing",
            };

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            if (item is PictureItem picture) grid.Children.Add(CreateThumbnail(picture.Path).Col(0));
            grid.Children.Add(new TextBlock
            {
                Text = item switch
                {
                    HeadingItem heading => heading.Text,
                    PassageItem passage => passage.Text,
                    PictureItem image => Path.GetFileName(image.Path),
                    FileItem file => Path.GetFileName(file.Path),
                    MissingItem missing => missing.Link,
                    _ => "",
                },
                FontSize = item is HeadingItem { Level: var level } ? Math.Max(14, 24 - level * 3) : 13,
                FontWeight = isHeading ? FontWeight.Bold : FontWeight.Normal,
                LineHeight = isHeading ? double.NaN : 20,
                Foreground = item is MissingItem ? Palette.Error : Palette.Text,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            }.Col(1));
            if (tag is not null) grid.Children.Add(CreateTag(tag, item).Col(2));

            var row = new Border
            {
                Tag = item,
                Background = isHeading ? Brushes.Transparent : Palette.Item,
                BorderThickness = new(1),
                CornerRadius = new(4),
                Padding = new(12, 7),
                Margin = isHeading ? new(0, 10, 0, 0) : item is PassageItem ? new(20, 0, 0, 0) : new(48, 0, 0, 0),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = grid,
            };
            row.PointerPressed += (_, e) =>
            {
                vm.Select(item);
                e.Handled = true;
            };
            return row;
        }

        private static Border CreateTag(string text, ScriptItem item) => new()
        {
            Background = item is GraphicItem ? Palette.Selected : Palette.Track,
            CornerRadius = new(8),
            Padding = new(8, 2),
            Margin = new(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, FontSize = 11, Foreground = item is GraphicItem ? Palette.Text : Palette.DimText },
        };

        private Border CreateThumbnail(string path)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            Load(image, path);
            return new Border { Width = ThumbnailWidth, Height = 54, Background = Palette.Track, Margin = new(0, 0, 12, 0), Child = image };
        }

        private async void Load(Image image, string path)
        {
            if (!thumbnails.TryGetValue(path, out var task))
            {
                if (thumbnails.Count >= MaximumThumbnails) thumbnails.Clear();
                thumbnails.Add(path, task = Task.Run(() => Decode(path)));
            }
            image.Source = await task;
        }

        private static Bitmap? Decode(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, ThumbnailWidth * 2);
            }
            catch (Exception)
            {
                // The file is damaged or was deleted, its name is still shown
                return null;
            }
        }
    }
}
