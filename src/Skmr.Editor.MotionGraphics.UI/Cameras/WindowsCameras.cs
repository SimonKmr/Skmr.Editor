using Emgu.CV;
using Emgu.CV.CvEnum;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Skmr.Editor.MotionGraphics.UI.Cameras
{
    /// <summary>All cameras that DirectShow knows, also virtual ones</summary>
    internal class WindowsCameras : ICameras
    {
        // Enough for a face, larger pictures could not be encoded fast enough on every computer
        private const int Width = 1280;
        private const int Height = 720;
        private const int FramesPerSecond = 30;

        private static readonly TimeSpan maximumSilence = TimeSpan.FromSeconds(3);

        // The previous one has to be closed completely before the same camera can be used again
        private static readonly object device = new();

        public IReadOnlyList<string> GetNames() => OperatingSystem.IsWindows() ? CameraDevices.GetNames() : [];

        public IDisposable Open(string name, Action<CameraFrame> received, Action<string> failed) => new Session(name, received, failed);

        /// <summary>Drivers can have problems if the program ends while a camera is still open.</summary>
        public static void WaitUntilClosed(TimeSpan maximum)
        {
            if (Monitor.TryEnter(device, maximum)) Monitor.Exit(device);
        }

        private sealed class Session : IDisposable
        {
            private readonly string name;
            private readonly Action<CameraFrame> received;
            private readonly Action<string> failed;
            private volatile bool isStopped;

            public Session(string name, Action<CameraFrame> received, Action<string> failed)
            {
                (this.name, this.received, this.failed) = (name, received, failed);
                new Thread(Run) { IsBackground = true, Name = "Webcam" }.Start();
            }

            public void Dispose() => isStopped = true;

            private void Run()
            {
                string? problem;
                lock (device)
                {
                    try
                    {
                        problem = isStopped ? null : Capture();
                    }
                    catch (Exception e)
                    {
                        // Also errors of the driver
                        problem = e.Message;
                    }
                }
                if (problem is not null && !isStopped) failed(problem);
            }

            // Everything has to happen in the same thread
            private string? Capture()
            {
                if (!OperatingSystem.IsWindows()) return "Webcams can only be used on Windows";
                var index = CameraDevices.GetNames().IndexOf(name);
                if (index < 0) return $"{name} is not connected anymore";
                using var capture = new VideoCapture(index, VideoCapture.API.DShow);
                if (!capture.IsOpened) return "The webcam could not be opened. Another program can be using it, or it is forbidden in the privacy settings of Windows.";

                // Without compression most of them only reach a few pictures per second. A camera that can not do it uses what is closest.
                // It has to be the last one, because the others reset it.
                capture.Set(CapProp.Fps, FramesPerSecond);
                capture.Set(CapProp.FrameWidth, Width);
                capture.Set(CapProp.FrameHeight, Height);
                capture.Set(CapProp.FourCC, VideoWriter.Fourcc('M', 'J', 'P', 'G'));

                using var picture = new Mat();
                using var converted = new Mat();
                var silence = Stopwatch.StartNew();
                while (!isStopped)
                {
                    if (!capture.Read(picture) || picture.IsEmpty)
                    {
                        if (silence.Elapsed > maximumSilence) return "The webcam does not send any pictures. Another program can be using it.";
                        Thread.Sleep(10);
                        continue;
                    }
                    silence.Restart();
                    CvInvoke.CvtColor(picture, converted, ColorConversion.Bgr2Bgra);
                    var pixels = new byte[converted.Width * converted.Height * 4];
                    Marshal.Copy(converted.DataPointer, pixels, 0, pixels.Length);
                    if (!isStopped) received(new CameraFrame(converted.Width, converted.Height, pixels));
                }
                return null;
            }
        }
    }
}
