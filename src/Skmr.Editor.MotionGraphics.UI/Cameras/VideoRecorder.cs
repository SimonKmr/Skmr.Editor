using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Codecs.Encoders;
using Skmr.Editor.Engine.Containers.Formats;
using Skmr.Editor.Engine.Containers.Mp4;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Cameras
{
    /// <param name="Path">null if there is no picture</param>
    /// <param name="Error">Why it is missing or not complete</param>
    public record RecordedVideo(string? Path, string? Error);

    /// <summary>
    /// Writes the pictures of a camera to an MP4 file while they are received. Every picture has its own time,
    /// because cameras take fewer of them when it is dark, and pictures are left out if the computer is too slow.
    /// </summary>
    internal sealed class VideoRecorder
    {
        // Times are milliseconds
        private const int TimeScale = 1000;
        private const float FramesPerSecond = 30;

        // More than for exported videos, noise is difficult to encode
        private const double BitsPerPixel = 0.2;

        // Every picture needs several megabytes
        private const int MaximumWaiting = 10;

        private readonly string path;
        private readonly BlockingCollection<(CameraFrame Frame, long Time)> waiting = new(MaximumWaiting);
        private readonly Task<string?> writing;
        private FileStream? stream;
        private Mp4Writer? writer;
        private OpenH264Enc? encoder;
        private (CameraFrame Frame, long Time)? last;
        private long length;
        private volatile bool isCancelled;

        /// <param name="path">The file is created with the first picture</param>
        public VideoRecorder(string path)
        {
            this.path = path;
            writing = Task.Factory.StartNew(Write, TaskCreationOptions.LongRunning);
        }

        /// <summary>Never waits.</summary>
        /// <param name="time">Since the beginning of the take</param>
        public void Add(CameraFrame frame, TimeSpan time)
        {
            try
            {
                waiting.TryAdd((frame, (long)time.TotalMilliseconds));
            }
            catch (InvalidOperationException)
            {
                // It was completed in the meantime
            }
        }

        /// <param name="length">Of the sound, the last picture stays until its end</param>
        public RecordedVideo Complete(TimeSpan length)
        {
            this.length = (long)length.TotalMilliseconds;
            waiting.CompleteAdding();
            var error = writing.Result;
            return new RecordedVideo(last is null ? null : path, error);
        }

        /// <summary>Removes the file.</summary>
        public void Cancel()
        {
            isCancelled = true;
            Complete(TimeSpan.Zero);
        }

        /// <returns>Why it did not work, null without problems</returns>
        private string? Write()
        {
            string? error = null;
            try
            {
                foreach (var (frame, time) in waiting.GetConsumingEnumerable())
                {
                    if (!isCancelled) Write(frame, time);
                }
                if (last is var (frameAtEnd, lastTime) && length > lastTime && !isCancelled) Encode(frameAtEnd, length);
            }
            catch (Exception e)
            {
                error = e.Message;
                // From now on nothing is accepted
                waiting.CompleteAdding();
            }

            try
            {
                encoder?.Dispose();
                writer?.Dispose();
            }
            catch (Exception e)
            {
                error ??= e.Message;
                last = null;
            }
            finally
            {
                stream?.Dispose();
            }
            if (stream is not null && (isCancelled || last is null)) TryDelete();
            return error;
        }

        private void Write(CameraFrame frame, long time)
        {
            if (last is var (lastFrame, lastTime))
            {
                // Belongs to the previous take, or the camera changed its size
                if (time <= lastTime || (frame.Width, frame.Height) != (lastFrame.Width, lastFrame.Height)) return;
                Encode(frame, time);
                return;
            }

            // The size has to be even
            var (width, height) = (frame.Width / 2 * 2, frame.Height / 2 * 2);
            encoder = new OpenH264Enc(width, height, FramesPerSecond, (int)(width * height * FramesPerSecond * BitsPerPixel));
            stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            writer = new Mp4Writer(stream, width, height, TimeScale, video: new H264Format());
            // A file begins with its first picture, which would move all others
            Encode(frame, 0);
        }

        private void Encode(CameraFrame frame, long time)
        {
            var image = new Frame<RGB>(encoder!.Width, encoder.Height);
            var target = image.GetSpan();
            for (int y = 0; y < image.Height; y++)
            {
                var row = frame.Pixels.AsSpan(y * frame.Width * 4);
                for (int x = 0; x < image.Width; x++) target[y * image.Width + x] = new RGB(row[x * 4 + 2], row[x * 4 + 1], row[x * 4]);
            }
            if (encoder.TryEncode(image, out var data) != EncoderState.Success) return;
            writer!.WriteFrame(time, data);
            last = (frame, time);
        }

        private void TryDelete()
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // It is not used
            }
        }
    }
}
