using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.Rendering;
using System;
using System.Collections.Generic;
using System.IO;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// Renders the frames of the video while it is paused, so that it can be played smoothly.
    /// Changes only affect the frames in which they are visible.
    /// </summary>
    public class RenderCacheViewModel
    {
        private const long MaximumSize = 8L << 30;
        private static readonly TimeSpan delay = TimeSpan.FromMilliseconds(500);

        private readonly DocumentViewModel document;
        private readonly CompositionsViewModel compositions;
        private readonly PlaybackViewModel playback;
        private readonly ExportViewModel export;
        private readonly DispatcherTimer start;
        private readonly DispatcherTimer progress;
        private FrameStore? store;
        private FrameRenderer? renderer;
        private IReadOnlyList<FrameRange> frames = [];
        private bool isOutdated = true;

        // The one to which the frames belong
        private Project? project;
        private bool isActive;
        private int shownVersion;

        public bool IsEnabled { get; private set; } = true;

        /// <summary>Why nothing can be stored, null without errors</summary>
        public string? Error { get; private set; }

        /// <summary>The frames that are ready, without gaps between the ones that belong to the same range</summary>
        public IReadOnlyList<(int Start, int End)> Ranges { get; private set; } = [];

        /// <summary><see cref="Ranges"/>, <see cref="IsEnabled"/> or <see cref="Error"/> changed</summary>
        public event Action? Changed;

        /// <summary>Whether the video is visible</summary>
        public bool IsActive
        {
            get => isActive;
            set
            {
                isActive = value;
                Update();
            }
        }

        public RenderCacheViewModel(DocumentViewModel document, CompositionsViewModel compositions, PlaybackViewModel playback, ExportViewModel export)
        {
            this.document = document;
            this.compositions = compositions;
            this.playback = playback;
            this.export = export;
            // Not after every step while something is dragged
            start = new DispatcherTimer(delay, DispatcherPriority.Background, (_, _) => Update());
            start.Stop();
            progress = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => ShowProgress());
            progress.Stop();

            document.Changed += OnChanged;
            playback.IsPlayingChanged += Update;
            export.Changed += Update;
        }

        public void Toggle()
        {
            IsEnabled = !IsEnabled;
            Error = null;
            if (!IsEnabled) Clear();
            Update();
            Changed?.Invoke();
        }

        /// <returns>The picture of the video as a file, null if it has to be drawn</returns>
        public byte[]? GetPicture(int frame)
        {
            if (store is null || !compositions.IsVideo || GetState(frame) is not UInt128 state) return null;
            try
            {
                return store.Read(frame, state);
            }
            catch (IOException)
            {
                return null;
            }
        }

        private UInt128? GetState(int frame)
        {
            // Everything is only examined again when the change is complete
            if (isOutdated || project != document.Project) return new FrameStates(document.Project).Get(frame);
            foreach (var range in frames)
            {
                if (frame >= range.Start && frame < range.End) return range.State;
            }
            return null;
        }

        private void OnChanged(Change change)
        {
            if ((change & (Change.Values | Change.Structure)) != 0)
            {
                isOutdated = true;
                Stop();
            }
            else if (!change.HasFlag(Change.Frame) || renderer is null) return;
            else
            {
                renderer.Position = playback.CurrentFrame;
                if (!renderer.IsDone || !renderer.IsFull) return;
                renderer = null;
            }
            start.Stop();
            start.Start();
        }

        private void Update()
        {
            start.Stop();
            if (!IsEnabled || !IsActive || !compositions.IsVideo)
            {
                Stop();
                return;
            }
            // Another project can already be there before its change is announced
            if (isOutdated || project != document.Project)
            {
                Stop();
                project = document.Project;
                frames = new FrameStates(project).GetRanges();
                isOutdated = false;
                UpdateRanges();
            }
            if (playback.IsPlaying || export.IsRunning)
            {
                Stop();
                return;
            }
            if (renderer is not null) return;

            try
            {
                store ??= new FrameStore(Math.Min(MaximumSize, FrameStore.GetFreeSpace() / 2));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Fail(e.Message);
                return;
            }
            renderer = new FrameRenderer(document.Project.Save(), frames, store, playback.CurrentFrame);
            progress.Start();
        }

        private void Stop()
        {
            renderer?.Cancel();
            renderer = null;
            progress.Stop();
        }

        private void Clear()
        {
            Stop();
            store?.Dispose();
            store = null;
            UpdateRanges();
        }

        private void Fail(string message)
        {
            IsEnabled = false;
            Error = "Cache: " + message;
            Clear();
            Changed?.Invoke();
        }

        private void ShowProgress()
        {
            var isDone = renderer?.IsDone != false;
            if (renderer?.Error is string error)
            {
                Fail(error);
                return;
            }
            if (store is not null && store.Version != shownVersion) UpdateRanges();
            if (isDone) progress.Stop();
        }

        private void UpdateRanges()
        {
            var result = new List<(int Start, int End)>();
            shownVersion = store?.Version ?? 0;
            foreach (var range in frames)
            {
                if (store is null || range.State is not UInt128 state) continue;
                for (int frame = range.Start; frame < range.End; frame++)
                {
                    if (!store.Contains(frame, state)) continue;
                    if (result.Count > 0 && result[^1].End == frame) result[^1] = (result[^1].Start, frame + 1);
                    else result.Add((frame, frame + 1));
                }
            }
            Ranges = result;
            Changed?.Invoke();
        }
    }
}
