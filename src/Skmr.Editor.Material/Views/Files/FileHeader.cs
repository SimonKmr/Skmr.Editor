using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components;
using System.Linq;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The upper part of a page: name and details of the file, the tools of the page, and whether it belongs to the collection</summary>
    internal class FileHeader : UserControl
    {
        // So much space always stays for the name, otherwise the tools move below it
        private const double MinimumNameWidth = 200, Spacing = 8;

        private readonly FilesViewModel vm;
        private readonly StackPanel tools = new() { Orientation = Orientation.Horizontal, Spacing = Spacing };
        private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = Spacing, Margin = new(8) };
        private readonly TextBlock details = new() { FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(8, 0, 8, 8) };

        /// <param name="metadata">null if they can not be shown in the page</param>
        public FileHeader(FilesViewModel vm, FileDetailsViewModel? metadata, params Control[] pageTools)
        {
            this.vm = vm;
            var name = Palette.CreateTitle("");
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var collection = Palette.CreateButton("", null, () =>
            {
                if (vm.Opened is not { } file) return;
                if (vm.IsInCollection(file)) vm.Remove(file);
                else vm.Add([file.Path]);
            });
            collection.Background = Palette.Item;

            tools.Children.AddRange(pageTools);
            buttons.Children.Add(collection);
            if (metadata is not null) buttons.Children.Add(DetailsView.CreateButton(metadata));

            Background = Palette.Background;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                RowDefinitions = new RowDefinitions("Auto,Auto"),
                Children =
                {
                    new StackPanel { Children = { name, details } }.Col(0),
                    tools,
                    buttons.Col(2),
                },
            };

            void Update()
            {
                if (vm.Opened is not { } file) return;
                name.Text = file.Name;
                var isInCollection = vm.IsInCollection(file);
                collection.Content = GetText(vm, !isInCollection);
                ToolTip.SetTip(collection, isInCollection ? "The file is not deleted (Delete)" : $"It is saved with the {vm.CollectionName.ToLowerInvariant()} where the file is");
            }
            vm.OpenedChanged += Update;
            vm.ListChanged += Update;
            Update();
        }

        /// <returns>What adding or removing a file is called</returns>
        public static string GetText(FilesViewModel vm, bool isAdded) => $"{(isAdded ? "Add to" : "Remove from")} {vm.CollectionName.ToLowerInvariant()}";

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = MinimumNameWidth;
            foreach (var control in tools.Children.Append(buttons).Where(x => x.IsVisible))
            {
                control.Measure(Size.Infinity);
                width += control.DesiredSize.Width + Spacing;
            }
            var isBelow = tools.Children.Count > 0 && width > availableSize.Width;
            tools.Row(isBelow ? 1 : 0).Col(isBelow ? 0 : 1).ColSpan(isBelow ? 3 : 1);
            tools.Margin = isBelow ? new(8, 0, 8, 8) : new(8, 8, 0, 8);
            return base.MeasureOverride(availableSize);
        }

        /// <param name="format">null while it is not known</param>
        public void SetDetails(string? format) => details.Text = format is null ? vm.Opened?.Path : $"{format}   {vm.Opened?.Path}";
    }
}
