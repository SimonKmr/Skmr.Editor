#if ENGINE
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Skmr.Editor.MotionGraphics.UI.Export;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    internal class ExportWindow : Window
    {
        private readonly Project project;
        private readonly ComboBox codec = new() { ItemsSource = new[] { "H.264", "AV1 (slow)" }, SelectedIndex = 0, Width = 160 };
        private readonly ComboBox container = new() { ItemsSource = new[] { "MP4", "MKV" }, SelectedIndex = 0, Width = 160 };
        private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1 };
        private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        private readonly Button start = new() { Content = "Export…" };
        private readonly Button close = new() { Content = "Close" };
        private CancellationTokenSource? cancellation;

        /// <param name="project">A copy, so that it does not change during the export</param>
        public ExportWindow(Project project, string? projectPath)
        {
            this.project = project;
            Title = "Export video";
            Width = 420;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Palette.Background;
            status.Text = $"{project.Width} x {project.Height}, {project.Fps} fps, {project.Length} frames";

            start.Click += async (_, _) => await Start(Path.GetFileNameWithoutExtension(projectPath) ?? "Video");
            close.Click += (_, _) =>
            {
                if (cancellation is null) Close();
                else cancellation.Cancel();
            };
            Closing += (_, e) =>
            {
                if (cancellation is null) return;
                cancellation.Cancel();
                e.Cancel = true;
            };

            Content = new StackPanel
            {
                Margin = new(16),
                Spacing = 12,
                Children =
                {
                    CreateRow("Codec", codec),
                    CreateRow("File format", container),
                    progress,
                    status,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { start, close },
                    },
                },
            };
        }

        private static DockPanel CreateRow(string name, Control control)
        {
            DockPanel.SetDock(control, Dock.Right);
            return new DockPanel { Children = { control, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } } };
        }

        private async Task Start(string name)
        {
            var extension = container.SelectedIndex == 0 ? "mp4" : "mkv";
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = name,
                DefaultExtension = extension,
                FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = ["*." + extension] }],
            });
            if (file?.TryGetLocalPath() is string path) await Export(path);
        }

        public async Task Export(string path)
        {
            var settings = new ExportSettings(path, codec.SelectedIndex == 0 ? VideoCodec.H264 : VideoCodec.Av1, container.SelectedIndex == 0 ? VideoContainer.Mp4 : VideoContainer.Mkv);
            using var source = new CancellationTokenSource();
            cancellation = source;
            start.IsEnabled = codec.IsEnabled = container.IsEnabled = false;
            close.Content = "Cancel";

            // Created here, so that the progress arrives on this thread
            var report = new Progress<int>(frames =>
            {
                if (cancellation is null) return;
                progress.Value = frames / (double)project.Length;
                status.Text = $"{frames} of {project.Length} frames";
            });

            string result;
            try
            {
                await Task.Run(() => VideoExporter.Export(project, settings, report, source.Token));
                progress.Value = 1;
                result = "Saved to " + path;
            }
            catch (OperationCanceledException)
            {
                progress.Value = 0;
                result = "Cancelled";
            }
            catch (Exception e)
            {
                progress.Value = 0;
                result = "Export failed: " + e.Message;
            }

            cancellation = null;
            status.Text = result;
            start.IsEnabled = codec.IsEnabled = container.IsEnabled = true;
            close.Content = "Close";
        }
    }
}
#endif
