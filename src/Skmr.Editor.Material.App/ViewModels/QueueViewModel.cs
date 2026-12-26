using Skmr.Editor.Analyzer;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.App.ViewModels
{
    public enum QueueState { Waiting, Running, Finished, Canceled, Failed }

    /// <summary>A video that is or was analyzed since the program started. Only <see cref="QueueViewModel"/> changes it.</summary>
    public class QueueItem(SourceFile file, VideoViewModel video)
    {
        public SourceFile File => file;

        // An analysis needs much memory, therefore only as long as it is active
        internal VideoViewModel? Video { get; set; } = video;

        // After reading the folders again the reason can be gone
        internal bool CanTryAgain { get; set; }

        public QueueState State { get; internal set; }

        /// <summary>From 0 to 1</summary>
        public double Progress { get; internal set; }

        /// <summary>Why it failed</summary>
        public string? Error { get; internal set; }

        /// <summary>What is measured, null as long as it is not known</summary>
        public IReadOnlyList<AnalyzerInfo>? Analyzers { get; internal set; }

        /// <summary>What was measured, only when it is finished</summary>
        public IReadOnlyList<DataInfo> Data { get; internal set; } = [];

        public bool IsActive => State is QueueState.Waiting or QueueState.Running;
    }

    /// <summary>The videos that are analyzed one after the other, and what became of them</summary>
    public class QueueViewModel
    {
        private readonly VideosViewModel videos;
        private readonly ProfilesViewModel profiles;
        private readonly LibraryViewModel library;
        private readonly List<QueueItem> items = [];

        /// <summary>The ones that were added last are at the end</summary>
        public IReadOnlyList<QueueItem> Items => items;
        public bool IsActive => items.Any(x => x.IsActive);

        /// <summary>Items were added or removed</summary>
        public event Action? Changed;

        /// <summary>Something about one of them changed</summary>
        public event Action<QueueItem>? ItemChanged;

        /// <summary>The analysis of a video was saved</summary>
        public event Action<string>? Finished;

        public QueueViewModel(LibraryViewModel library, VideosViewModel videos, ProfilesViewModel profiles)
        {
            (this.library, this.videos, this.profiles) = (library, videos, profiles);
            videos.VideoChanged += video =>
            {
                if (items.FirstOrDefault(x => x.Video == video && x.IsActive) is { } item) Update(item);
            };
        }

        /// <returns>null if it was not analyzed since the program started</returns>
        public QueueItem? Find(string path) => items.FirstOrDefault(x => FilesViewModel.PathComparer.Equals(x.File.Path, path));

        /// <returns>The videos without an analysis that are not in the queue yet</returns>
        /// <param name="folder">null for the whole library</param>
        public IReadOnlyList<SourceFile> GetMissing(LibraryFolder? folder)
        {
            // Trying the failed ones again without a change would only fail again
            var known = items.Where(x => x.IsActive || x.State == QueueState.Failed && !x.CanTryAgain).Select(x => x.File.Path).ToHashSet(FilesViewModel.PathComparer);
            return [.. library.GetFiles(folder).Where(x => x.Kind == FileKind.Video && !library.IsAnalyzed(x) && !known.Contains(x.Path)).OrderBy(x => x.Path, StringComparer.CurrentCultureIgnoreCase)];
        }

        /// <summary>An existing analysis is replaced as soon as the new one is finished.</summary>
        public void Analyze(IEnumerable<SourceFile> files)
        {
            var added = new List<QueueItem>();
            foreach (var file in files.Where(x => x.Kind == FileKind.Video))
            {
                var old = Find(file.Path);
                if (old?.IsActive == true) continue;
                if (old is not null) items.Remove(old);
                var item = new QueueItem(file, videos.Analyze(file.Path));
                items.Add(item);
                added.Add(item);
            }
            if (added.Count == 0) return;
            Changed?.Invoke();
            foreach (var item in added)
            {
                Update(item);
                _ = LoadAnalyzers(item);
            }
        }

        // The profile can still be changed until the analysis begins
        private async Task LoadAnalyzers(QueueItem item)
        {
            var result = await Task.Run<IReadOnlyList<AnalyzerInfo>?>(() =>
            {
                try
                {
                    return [.. profiles.Get(item.File.Path).GetAnalyzers()];
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    // The analysis reports it
                    return null;
                }
            });
            if (!item.IsActive) return;
            item.Analyzers = result;
            ItemChanged?.Invoke(item);
        }

        private void Update(QueueItem item)
        {
            if (item.Video is not { } video) return;
            var error = video.Error ?? video.AnalysisError;
            var state = video.State switch
            {
                AnalysisState.Waiting => QueueState.Waiting,
                AnalysisState.Running => QueueState.Running,
                _ when error is not null => QueueState.Failed,
                _ => video.IsCanceled ? QueueState.Canceled : QueueState.Finished,
            };
            var hasStarted = state == QueueState.Running && item.State != state;
            (item.State, item.Progress, item.Error) = (state, video.Progress, state == QueueState.Failed ? error : null);
            if (hasStarted) _ = LoadAnalyzers(item);
            if (state == QueueState.Finished)
            {
                item.Data = video.Analysis?.Data ?? [];
                library.MarkAnalyzed(item.File.Path);
                Finished?.Invoke(item.File.Path);
            }
            if (!item.IsActive) item.Video = null;
            ItemChanged?.Invoke(item);
        }

        public void Cancel(QueueItem item)
        {
            if (item.Video is { } video) videos.Cancel(video);
        }

        public void CancelAll() => videos.CancelAll();

        /// <summary>The user can have solved the problem of the ones that failed.</summary>
        public void AllowFailed()
        {
            foreach (var item in items.Where(x => x.State == QueueState.Failed)) item.CanTryAgain = true;
            Changed?.Invoke();
        }

        /// <summary>Removes everything that is not waiting or running.</summary>
        public void Clear()
        {
            items.RemoveAll(x => !x.IsActive);
            Changed?.Invoke();
        }
    }
}
