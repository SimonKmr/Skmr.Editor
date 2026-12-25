using Skmr.Editor.MotionGraphics.UI.Export;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>Exports a copy of the project, so that it can be edited meanwhile.</summary>
    public class ExportViewModel
    {
        private readonly DocumentViewModel document;
        private CancellationTokenSource? cancellation;

        public VideoCodec Codec { get; set; } = VideoCodec.H264;
        public VideoContainer Container { get; set; } = VideoContainer.Mp4;

        public bool IsRunning => cancellation is not null;

        /// <summary>From 0 to 1</summary>
        public double Progress { get; private set; }
        public string Status { get; private set; } = "";

        public event Action? Changed;

        public ExportViewModel(DocumentViewModel document) => this.document = document;

        public void Cancel() => cancellation?.Cancel();

        public async Task Start(string path)
        {
            if (IsRunning) return;

            document.Commit();
            if (document.Project.Main.Layers.Count == 0)
            {
                Report(0, "There is nothing to export yet, add clips in the Nonlinear Editor");
                return;
            }
            var project = Project.Load(document.Project.Save());
            var settings = new ExportSettings(path, Codec, Container);
            using var source = new CancellationTokenSource();
            cancellation = source;
            Report(0, "Starting");

            // Created here, so that the progress arrives on this thread
            var progress = new Progress<int>(frames =>
            {
                if (cancellation == source) Report(frames / (double)project.Length, $"{frames} of {project.Length} frames");
            });

            var (result, status) = (0.0, "Cancelled");
            try
            {
                await Task.Run(() => VideoExporter.Export(project, settings, progress, source.Token));
                (result, status) = (1, "Saved to " + path);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                status = "Export failed: " + e.Message;
            }

            cancellation = null;
            Report(result, status);
        }

        private void Report(double progress, string status)
        {
            Progress = progress;
            Status = status;
            Changed?.Invoke();
        }
    }
}
