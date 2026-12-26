using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Skmr.Editor.Material.Sound
{
    /// <summary>Plays sound on Linux with PulseAudio, or with PipeWire, which offers the same functions.</summary>
    internal sealed class PulseOutput : ISoundOutput
    {
        //https://freedesktop.org/software/pulseaudio/doxygen/simple.html
        private const string Library = "libpulse-simple.so.0";
        private const int Playback = 1;
        private const int Float32LittleEndian = 5;
        private const uint Automatic = uint.MaxValue;

        private const int BuffersPerSecond = 50;

        // Enough to continue during short interruptions, changes are audible after this time
        private const int QueuedBuffers = 6;

        private readonly int sampleRate;
        private readonly Action<float[]> fill;
        private readonly IntPtr connection;
        private readonly object positionLock = new();
        private long measuredPosition;
        private long measuredAt;
        private long written;
        private volatile bool isStopped;

        /// <summary>Waits until the connection exists.</summary>
        public PulseOutput(int sampleRate, Action<float[]> fill)
        {
            (this.sampleRate, this.fill) = (sampleRate, fill);
            var format = new SampleFormat { Format = Float32LittleEndian, Rate = (uint)sampleRate, Channels = SoundOutput.Channels };
            var bufferSize = (uint)(sampleRate / BuffersPerSecond * SoundOutput.Channels * sizeof(float));
            var buffer = new BufferAttributes { MaximumLength = Automatic, TargetLength = bufferSize * QueuedBuffers, Prebuffering = Automatic, MinimumRequest = Automatic, FragmentSize = Automatic };
            connection = pa_simple_new(null, "Skmr.Editor", Playback, null, "Playback", format, IntPtr.Zero, buffer, out var error);
            if (connection == IntPtr.Zero) throw new SoundDeviceException($"The sound device could not be opened ({Marshal.PtrToStringUTF8(pa_strerror(error))})");

            new Thread(Play) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Sound" }.Start();
        }

        // Estimated from the last measurement, because asking the server can take long
        public long Position
        {
            get
            {
                lock (positionLock)
                {
                    if (measuredAt == 0) return 0;
                    var position = measuredPosition + (long)(Stopwatch.GetElapsedTime(measuredAt).TotalSeconds * sampleRate);
                    return Math.Clamp(position, 0, written);
                }
            }
        }

        private void Play()
        {
            var samples = new float[sampleRate / BuffersPerSecond * SoundOutput.Channels];
            var total = 0L;
            while (!isStopped)
            {
                fill(samples);
                // Waits until there is space for them
                if (pa_simple_write(connection, samples, (nuint)samples.Length * sizeof(float), out _) < 0)
                {
                    // The device is gone. The time still has to run, otherwise the picture would stop as well
                    lock (positionLock) written = long.MaxValue;
                    break;
                }
                total += samples.Length / SoundOutput.Channels;

                var latency = pa_simple_get_latency(connection, out var error);
                lock (positionLock)
                {
                    written = total;
                    if (error != 0) continue;
                    var position = total - (long)(latency / 1e6 * sampleRate);
                    // Nothing is audible as long as the server only collects the first samples
                    if (position <= 0 && measuredAt == 0) continue;
                    (measuredPosition, measuredAt) = (position, Stopwatch.GetTimestamp());
                }
            }
            pa_simple_free(connection);
        }

        /// <summary>Returns immediately, the connection is closed by the other thread.</summary>
        public void Dispose() => isStopped = true;

        [StructLayout(LayoutKind.Sequential)]
        private struct SampleFormat
        {
            public int Format;
            public uint Rate;
            public byte Channels;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BufferAttributes
        {
            public uint MaximumLength;
            public uint TargetLength;
            public uint Prebuffering;
            public uint MinimumRequest;
            public uint FragmentSize;
        }

        [DllImport(Library)]
        private static extern IntPtr pa_simple_new([MarshalAs(UnmanagedType.LPUTF8Str)] string? server, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int direction,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? device, [MarshalAs(UnmanagedType.LPUTF8Str)] string streamName, in SampleFormat format, IntPtr channelMap, in BufferAttributes attributes, out int error);

        [DllImport(Library)]
        private static extern int pa_simple_write(IntPtr connection, float[] data, nuint size, out int error);

        [DllImport(Library)]
        private static extern ulong pa_simple_get_latency(IntPtr connection, out int error);

        [DllImport(Library)]
        private static extern void pa_simple_free(IntPtr connection);

        [DllImport("libpulse.so.0")]
        private static extern IntPtr pa_strerror(int error);
    }
}
