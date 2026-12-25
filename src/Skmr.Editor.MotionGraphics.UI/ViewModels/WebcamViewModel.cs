using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.Cameras;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// Films the speaker during the takes. The camera is only switched on while the soundbooth is open and one is selected.
    /// </summary>
    public class WebcamViewModel(ICameras cameras)
    {
        private readonly object receiving = new();
        private IDisposable? session;
        private volatile object? currentSession;
        private VideoRecorder? recorder;
        private Func<TimeSpan?>? getTime;
        private CameraFrame? frame;
        private bool isPending;
        private bool isActive;

        public IReadOnlyList<string> Names { get; private set; } = [];

        /// <summary>null if nothing is filmed</summary>
        public string? Selected { get; private set; }

        /// <summary>The window with the picture is hidden, the camera films nevertheless.</summary>
        public bool IsHidden { get; private set; }

        /// <summary>Why there is no picture, null without problems</summary>
        public string? Error { get; private set; }

        /// <summary>The newest picture, null as long as there is none</summary>
        public CameraFrame? Frame
        {
            get { lock (receiving) return frame; }
        }

        /// <summary>Another camera, it has a problem, or its picture was hidden or shown</summary>
        public event Action? Changed;

        /// <summary>There is a new picture</summary>
        public event Action? FrameReceived;

        /// <summary>Whether the soundbooth is open</summary>
        internal bool IsActive
        {
            set
            {
                if (value == isActive) return;
                isActive = value;
                if (value) Refresh();
                Restart();
            }
        }

        public void Refresh()
        {
            var names = cameras.GetNames();
            // It stays selected if it is not connected at the moment
            Names = Selected is null || names.Contains(Selected) ? names : [.. names, Selected];
        }

        /// <param name="name">null to film nothing</param>
        public void Select(string? name)
        {
            // Again after an error, for example because another program used it
            if (name == Selected && Error is null) return;
            Selected = name;
            Restart();
        }

        public void ToggleHidden()
        {
            IsHidden = !IsHidden;
            Changed?.Invoke();
        }

        private void Restart()
        {
            session?.Dispose();
            session = null;
            lock (receiving) frame = null;
            Error = null;
            if (isActive && Selected is not null)
            {
                // Belongs to its callbacks, the old camera can still have some
                var current = new object();
                currentSession = current;
                session = cameras.Open(Selected, x => Receive(current, x), x => Dispatcher.UIThread.Post(() => Fail(current, x)));
            }
            else currentSession = null;
            Changed?.Invoke();
        }

        // Called by the thread of the camera
        private void Receive(object origin, CameraFrame received)
        {
            lock (receiving)
            {
                if (origin != currentSession) return;
                frame = received;
                if (recorder is not null && getTime!() is TimeSpan time) recorder.Add(received, time);
                if (isPending) return;
                isPending = true;
            }
            Dispatcher.UIThread.Post(() =>
            {
                lock (receiving) isPending = false;
                FrameReceived?.Invoke();
            }, DispatcherPriority.Render);
        }

        private void Fail(object origin, string problem)
        {
            if (origin != currentSession) return;
            session?.Dispose();
            (session, currentSession) = (null, null);
            lock (receiving) frame = null;
            Error = problem;
            Changed?.Invoke();
        }

        #region Recording

        /// <summary>Films a take, if a camera is selected.</summary>
        /// <param name="getTime">Length of the take until now, null before it begins. Called by another thread.</param>
        internal void Begin(string path, Func<TimeSpan?> getTime) => Replace(CreateRecorder(path), getTime);

        /// <summary>Completes a take and films the next one, without losing pictures in between.</summary>
        /// <param name="length">Of the completed take</param>
        /// <returns>null if nothing was filmed</returns>
        internal RecordedVideo? Continue(TimeSpan length, string nextPath, Func<TimeSpan?> getTime) => Replace(CreateRecorder(nextPath), getTime)?.Complete(length);

        /// <returns>null if nothing was filmed</returns>
        internal RecordedVideo? Complete(TimeSpan length) => Replace(null, null)?.Complete(length);

        /// <summary>Removes what was filmed until now.</summary>
        internal void Cancel() => Replace(null, null)?.Cancel();

        private VideoRecorder? CreateRecorder(string path) => session is null ? null : new VideoRecorder(path);

        /// <returns>The previous one</returns>
        private VideoRecorder? Replace(VideoRecorder? next, Func<TimeSpan?>? getTime)
        {
            lock (receiving)
            {
                var result = recorder;
                (recorder, this.getTime) = (next, getTime);
                return result;
            }
        }

        #endregion
    }
}
