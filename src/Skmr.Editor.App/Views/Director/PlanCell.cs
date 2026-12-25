using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Skmr.Editor.App.Directing;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Explorer;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components.Explorer;
using Skmr.Editor.UI.Components;
using System;
using System.Linq;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>What a column shows during a passage. The first click selects it, the next one opens the list in which something else can be chosen.</summary>
    internal class PlanCell : UserControl
    {
        private const long PictureStep = 1000;

        private readonly MainViewModel main;
        private readonly DirectorViewModel vm;
        private readonly PlanPassage passage;
        private readonly PlanColumn column;
        private readonly Image image = new() { Stretch = Stretch.UniformToFill };
        private readonly TextBlock name = new() { FontSize = 12, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock detail = new() { FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock sign = new() { FontSize = 11, Foreground = Palette.DimText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border picture;
        private readonly Rectangle dashes = new() { Stroke = Palette.DimText, StrokeThickness = 1, StrokeDashArray = [4, 3], RadiusX = 3, RadiusY = 3, Opacity = 0.6 };

        private bool IsSelected => vm.SelectedPassage?.Number == passage.Number && vm.SelectedColumn?.Id == column.Id;

        /// <param name="isCard">The text is below the picture</param>
        public PlanCell(MainViewModel main, PlanPassage passage, PlanColumn column, bool isCard)
        {
            (this.main, vm, this.passage, this.column) = (main, main.Director, passage, column);
            var (width, height) = isCard ? (112, 63) : (78, 44);
            picture = new Border
            {
                Width = width + 4,
                Height = height + 4,
                BorderThickness = new(2),
                CornerRadius = new(4),
                Child = new Panel { ClipToBounds = true, Children = { dashes, image, sign } },
            };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = isCard ? new(2, 2, 0, 0) : new(8, 0, 4, 0), Children = { name, detail } };
            Grid.SetColumn(texts, isCard ? 0 : 1);
            Grid.SetRow(texts, isCard ? 1 : 0);
            Content = new Grid
            {
                Background = Brushes.Transparent,
                Width = isCard ? width + 4 : double.NaN,
                ColumnDefinitions = new ColumnDefinitions(isCard ? "*" : "Auto,*"),
                RowDefinitions = new RowDefinitions(isCard ? "Auto,34" : "*"),
                Children = { picture, texts },
            };
            VerticalAlignment = VerticalAlignment.Center;
            Cursor = new Cursor(StandardCursorType.Hand);
            Update();
        }

        /// <summary>Shows pictures that were loaded, the selection and what fills a gap. Everything else needs a new cell.</summary>
        public void Update()
        {
            var contents = vm.GetContents(passage, column, out var isAutomatic);
            var content = contents.Count > 0 ? contents[0] : null;
            var filling = isAutomatic && content is null ? vm.GetFilling(passage, column) : null;
            if (filling is not null) content = new(PlanContentKind.File, filling.VideoPath, Start: filling.VideoStart);

            string? problem = null, description = null;
            Bitmap? bitmap = null;
            detail.Text = null;
            switch (content?.Kind)
            {
                case PlanContentKind.Graphic:
                    bitmap = vm.Pictures.Get(content);
                    name.Text = content.Source;
                    if (main.Document.Project.FindTemplate(content.Source) is null) problem = "Does not exist";
                    break;
                case PlanContentKind.Webcam:
                    name.Text = "Webcam";
                    if (passage.Take is { Video: string path } take)
                    {
                        detail.Text = $"Take {take.Number}";
                        bitmap = GetPicture(path, take.Start);
                    }
                    else problem = "Not recorded";
                    break;
                case PlanContentKind.File:
                    name.Text = System.IO.Path.GetFileName(content.Source);
                    problem = main.Media.Get(content.Source).Error;
                    bitmap = GetPicture(content.Source, content.Start);
                    if (content.End is double end)
                    {
                        var time = $"{VideoTexts.GetDuration(TimeSpan.FromSeconds(content.Start))} – {VideoTexts.GetDuration(TimeSpan.FromSeconds(end))}";
                        var segment = vm.FindSegment(content)?.Name;
                        // There is not enough space for the end next to a name
                        detail.Text = segment is null ? time : $"{segment}, {VideoTexts.GetDuration(TimeSpan.FromSeconds(content.Start))}";
                        description = $"{name.Text}\n{(segment is null ? "" : segment + ", ")}{time}";
                    }
                    else if (FileKinds.Get(content.Source) == FileKind.Video) detail.Text = VideoTexts.GetDuration(TimeSpan.FromSeconds(content.Start));
                    break;
                default:
                    name.Text = "";
                    break;
            }
            if (contents.Count > 1) detail.Text = $"and {contents.Count - 1} more";
            if (problem is not null) detail.Text = problem;
            detail.Foreground = problem is null ? Palette.DimText : Palette.Error;

            image.Source = bitmap;
            // Only fills a gap, it can be something else after the next change
            image.Opacity = filling is null ? 1 : 0.55;
            name.Foreground = filling is null ? Palette.Text : Palette.DimText;
            dashes.IsVisible = content is null;
            sign.Text = content is not null ? "" : isAutomatic ? "+" : "Nothing";
            picture.Background = content is null ? null : Palette.Item;
            picture.BorderBrush = IsSelected ? Palette.Accent : Brushes.Transparent;
            ToolTip.SetTip(this, problem ?? description ?? (filling is not null ? $"{name.Text} fills the gap" : content is null ? "Choose what is shown during this passage"
                : isAutomatic ? $"{name.Text}, comes from the script" : name.Text));
        }

        private Bitmap? GetPicture(string path, double seconds)
        {
            var file = main.Media.Get(path);
            var time = (long)(seconds * 1000);
            return file.Kind == FileKind.Video && file.Duration is not null ? main.Media.GetFrame(file, time, PictureStep) ?? file.Picture : file.Picture;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var properties = e.GetCurrentPoint(this).Properties;
            if (!properties.IsLeftButtonPressed && !properties.IsRightButtonPressed) return;
            var wasSelected = IsSelected;
            if (!wasSelected) vm.Select(passage, column);
            // An empty one does not have anything else that could be done with it
            if (wasSelected || properties.IsRightButtonPressed || dashes.IsVisible) Choose();
            e.Handled = true;
        }

        private void Choose()
        {
            var flyout = new ChooserFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            var isChosen = false;
            var current = vm.GetContents(passage, column, out var isAutomatic) is [{ Kind: PlanContentKind.Graphic } graphic] ? graphic : null;
            var box = new TextBox { Text = current?.Text, FontSize = 12, AcceptsReturn = true, MaxHeight = 80, Watermark = "Text of the motion graphic", Margin = new(8, 0, 8, 6) };
            var explorer = new ContentExplorer(main, passage, column, content =>
            {
                isChosen = true;
                flyout.Complete();
                // The text belongs to the passage, not to the template
                if (current is not null && content?.Kind == PlanContentKind.Graphic && (!isAutomatic || box.Text != current.Text)) content = content with { Text = box.Text ?? "" };
                vm.SetContent(passage, column, content);
            }, flyout.Complete);
            var content = new DockPanel { Width = 366, Height = 400 };
            if (current is not null)
            {
                DockPanel.SetDock(box, Dock.Top);
                content.Children.Add(box);
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Escape) return;
                    isChosen = true;
                    flyout.Hide();
                    e.Handled = true;
                };
                flyout.Closed += (_, _) =>
                {
                    // Something else could have been chosen
                    if (!isChosen && box.Text != current.Text) vm.SetContent(passage, column, current with { Text = box.Text ?? "" });
                };
            }
            content.Children.Add(new ExplorerView(explorer, ExplorerLayout.Tiles));
            flyout.Closed += (_, _) => explorer.Dispose();
            flyout.Content = content;
            flyout.ShowAt(picture);
        }
    }
}
