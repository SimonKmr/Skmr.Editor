using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Skmr.Editor.MotionGraphics.UI.Export;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.IO;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Saves the video of the nonlinear editor as a file.</summary>
    internal class ExportControl : UserControl
    {
        private readonly DocumentViewModel document;
        private readonly ExportViewModel vm;

        public ExportControl(DocumentViewModel document, ExportViewModel vm)
        {
            this.document = document;
            this.vm = vm;

            var codec = CreateBox(["H.264", "AV1 (slow)"], x => vm.Codec = (VideoCodec)x);
            var container = CreateBox(["MP4", "MKV"], x => vm.Container = (VideoContainer)x);
            var progress = new ProgressBar { Minimum = 0, Maximum = 1, Margin = new(8, 8, 8, 0) };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Palette.DimText, Margin = new(8, 0) };

            var button = Palette.CreateButton("", null, () =>
            {
                if (vm.IsRunning) vm.Cancel();
                else SelectFile();
            });
            button.Background = Palette.Item;
            button.Margin = new(8, 0);

            Width = 436;
            Content = new StackPanel
            {
                Spacing = 4,
                Children = { Palette.CreateTitle("Export video"), new PropertyRow("Codec", codec), new PropertyRow("File format", container), button, progress, status },
            };

            void Update()
            {
                codec.IsEnabled = container.IsEnabled = !vm.IsRunning;
                button.Content = vm.IsRunning ? "Cancel" : "Export…";
                progress.Value = vm.Progress;
                status.Text = vm.Status;
            }
            vm.Changed += Update;
            Update();
        }

        private static ComboBox CreateBox(string[] items, Action<int> select)
        {
            var box = Palette.CreateComboBox();
            box.ItemsSource = items;
            box.SelectedIndex = 0;
            box.SelectionChanged += (_, _) => select(box.SelectedIndex);
            return box;
        }

        private async void SelectFile()
        {
            // Completes the input in a text box
            TopLevel.GetTopLevel(this)!.FocusManager?.ClearFocus();

            var extension = vm.Container == VideoContainer.Mp4 ? "mp4" : "mkv";
            var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(document.FilePath) ?? "Video",
                DefaultExtension = extension,
                FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = ["*." + extension] }],
            });
            if (file?.TryGetLocalPath() is string path) await vm.Start(path);
        }
    }
}
