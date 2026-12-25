using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Engine.Containers.Wav;
using Skmr.Editor.Material.Sound;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Skmr.Editor.App.Sound
{
    /// <param name="Levels">The loudest sample of every part from 0 to 1, see <see cref="TakeRecorder.LevelsPerSecond"/></param>
    /// <param name="Error">Why it could not be written completely</param>
    public record RecordedTake(string Path, TimeSpan Length, IReadOnlyList<float> Levels, string? Error);

    /// <summary>Writes what is received from a microphone to WAV files, one after the other without a gap.</summary>
    internal sealed class TakeRecorder
    {
        public const int SampleRate = AudioMixer.SampleRate;
        public const int LevelsPerSecond = Waveform.PartsPerSecond;
        private const int LevelLength = SampleRate / LevelsPerSecond;

        private static readonly TimeSpan maximumBlock = TimeSpan.FromMilliseconds(100);

        private readonly object writing = new();
        private readonly Stopwatch sinceReceived = Stopwatch.StartNew();
        private string path;
        private WavWriter writer;
        private List<float> levels = [];
        private int current;
        private int currentCount;
        private string? error;
        private bool isCompleted;

        /// <exception cref="IOException">The file can not be created</exception>
        /// <exception cref="UnauthorizedAccessException">The file can not be created</exception>
        public TakeRecorder(string path)
        {
            this.path = path;
            writer = new WavWriter(path, SampleRate, 1);
        }

        /// <summary>Of the current take</summary>
        public string Path => path;

        public TimeSpan Length
        {
            get { lock (writing) return TimeSpan.FromSeconds(writer.Length / (double)SampleRate); }
        }

        /// <summary>The length at this moment, although samples arrive in blocks. null before the first ones.</summary>
        public TimeSpan? Position
        {
            get
            {
                lock (writing)
                {
                    if (writer.Length == 0) return null;
                    var waiting = sinceReceived.Elapsed;
                    return Length + (waiting < maximumBlock ? waiting : maximumBlock);
                }
            }
        }

        /// <summary>Since the last samples</summary>
        public TimeSpan Silence
        {
            get { lock (writing) return sinceReceived.Elapsed; }
        }

        /// <summary>The file could not be written</summary>
        public string? Error
        {
            get { lock (writing) return error; }
        }

        public float[] GetLevels()
        {
            lock (writing) return [.. levels];
        }

        /// <summary>Has to be called when the microphone was opened, which can take a while.</summary>
        public void Begin()
        {
            lock (writing) sinceReceived.Restart();
        }

        /// <summary>Called by the thread of the microphone</summary>
        public void Receive(ReadOnlySpan<short> samples)
        {
            lock (writing)
            {
                if (error is not null || isCompleted) return;
                try
                {
                    writer.Write(samples);
                }
                catch (IOException e)
                {
                    error = e.Message;
                    return;
                }
                // It can have taken a while
                sinceReceived.Restart();
                foreach (var sample in samples)
                {
                    current = Math.Max(current, Math.Abs((int)sample));
                    if (++currentCount < LevelLength) continue;
                    levels.Add(Math.Min(1, current / (float)short.MaxValue));
                    (current, currentCount) = (0, 0);
                }
            }
        }

        /// <summary>Begins the same take again.</summary>
        public void Restart()
        {
            lock (writing)
            {
                writer.Clear();
                Reset();
            }
        }

        private void Reset()
        {
            levels = [];
            (current, currentCount) = (0, 0);
        }

        /// <summary>Completes the take and begins the next one.</summary>
        /// <exception cref="IOException">The file can not be created, the current take goes on</exception>
        /// <exception cref="UnauthorizedAccessException">The file can not be created, the current take goes on</exception>
        public RecordedTake Continue(string nextPath)
        {
            var next = new WavWriter(nextPath, SampleRate, 1);
            WavWriter oldWriter;
            RecordedTake result;
            lock (writing)
            {
                oldWriter = writer;
                result = CreateTake();
                (path, writer, error) = (nextPath, next, null);
                Reset();
            }
            // The microphone does not have to wait for it
            return Close(oldWriter, result);
        }

        /// <summary>Nothing is recorded anymore afterwards.</summary>
        public RecordedTake Complete()
        {
            lock (writing)
            {
                isCompleted = true;
                return Close(writer, CreateTake());
            }
        }

        private RecordedTake CreateTake() => new(path, Length, levels, error);

        private static RecordedTake Close(WavWriter writer, RecordedTake take)
        {
            try
            {
                writer.Dispose();
            }
            catch (IOException e)
            {
                return take with { Error = take.Error ?? e.Message };
            }
            return take;
        }
    }
}
