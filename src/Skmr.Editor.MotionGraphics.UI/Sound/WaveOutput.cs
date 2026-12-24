using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace Skmr.Editor.MotionGraphics.UI.Sound
{
    /// <summary>
    /// Plays stereo sound on the default device of Windows until it is disposed.
    /// </summary>
    internal sealed class WaveOutput : IDisposable
    {
        //https://learn.microsoft.com/windows/win32/multimedia/waveform-functions
        private const int Channels = 2;
        private const int BytesPerFrame = Channels * sizeof(short);

        // Enough to continue during short interruptions, changes are audible after this time
        private const int BufferCount = 12;
        private const int BuffersPerSecond = 50;

        private const uint DefaultDevice = uint.MaxValue;
        private const uint EventCallback = 0x00050000;
        private const uint TimeInSamples = 2;
        private const uint TimeInBytes = 4;
        private const uint HeaderIsQueued = 0x10;

        private readonly Action<float[]> fill;
        private readonly AutoResetEvent bufferPlayed = new(false);
        private readonly object handleLock = new();
        private readonly Thread thread;
        private readonly int bufferFrames;
        private readonly float[] samples;
        private IntPtr handle;
        private volatile bool isStopped;

        /// <param name="fill">Called by another thread to receive the next interleaved samples between -1 and 1</param>
        /// <exception cref="Win32Exception">There is no device for sound</exception>
        public WaveOutput(int sampleRate, Action<float[]> fill)
        {
            this.fill = fill;
            bufferFrames = sampleRate / BuffersPerSecond;
            samples = new float[bufferFrames * Channels];

            var format = new WaveFormat
            {
                Format = 1, // PCM
                Channels = Channels,
                SampleRate = (uint)sampleRate,
                BytesPerSecond = (uint)(sampleRate * BytesPerFrame),
                BytesPerFrame = BytesPerFrame,
                BitsPerSample = 16,
            };
            var status = waveOutOpen(out handle, DefaultDevice, format, bufferPlayed.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, EventCallback);
            if (status != 0)
            {
                bufferPlayed.Dispose();
                throw new Win32Exception($"The sound device could not be opened (error {status})");
            }

            thread = new Thread(Play) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Sound" };
            thread.Start();
        }

        /// <summary>Samples per channel that were audible so far</summary>
        public long Position
        {
            get
            {
                lock (handleLock)
                {
                    var time = new WaveTime { Type = TimeInSamples };
                    if (handle == IntPtr.Zero || waveOutGetPosition(handle, ref time, (uint)Marshal.SizeOf<WaveTime>()) != 0) return 0;
                    return time.Type == TimeInBytes ? time.Value / BytesPerFrame : time.Type == TimeInSamples ? time.Value : 0;
                }
            }
        }

        private unsafe void Play()
        {
            var headerSize = (uint)sizeof(WaveHeader);
            var bufferSize = bufferFrames * BytesPerFrame;
            var headers = (WaveHeader*)NativeMemory.AllocZeroed(BufferCount, headerSize);
            var data = (byte*)NativeMemory.AllocZeroed(BufferCount, (nuint)bufferSize);

            for (int i = 0; i < BufferCount; i++)
            {
                headers[i].Data = (IntPtr)(data + i * bufferSize);
                headers[i].Size = (uint)bufferSize;
                waveOutPrepareHeader(handle, headers + i, headerSize);
            }

            while (!isStopped)
            {
                // The buffers are always finished in the same order
                for (int i = 0; i < BufferCount && !isStopped; i++)
                {
                    while ((headers[i].Flags & HeaderIsQueued) != 0 && !isStopped) bufferPlayed.WaitOne(100);
                    if (isStopped) break;

                    fill(samples);
                    var target = (short*)headers[i].Data;
                    for (int j = 0; j < samples.Length; j++) target[j] = (short)MathF.Round(samples[j] * short.MaxValue);
                    waveOutWrite(handle, headers + i, headerSize);
                }
            }

            lock (handleLock)
            {
                waveOutReset(handle);
                for (int i = 0; i < BufferCount; i++) waveOutUnprepareHeader(handle, headers + i, headerSize);
                waveOutClose(handle);
                handle = IntPtr.Zero;
            }
            NativeMemory.Free(headers);
            NativeMemory.Free(data);
            bufferPlayed.Dispose();
        }

        /// <summary>Returns immediately, the device is closed by the other thread.</summary>
        public void Dispose() => isStopped = true;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WaveFormat
        {
            public ushort Format;
            public ushort Channels;
            public uint SampleRate;
            public uint BytesPerSecond;
            public ushort BytesPerFrame;
            public ushort BitsPerSample;
            public ushort ExtraSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            public IntPtr Data;
            public uint Size;
            public uint RecordedSize;
            public IntPtr User;
            public uint Flags;
            public uint Loops;
            public IntPtr Next;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential, Size = 12)]
        private struct WaveTime
        {
            public uint Type;
            public uint Value;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveOutOpen(out IntPtr handle, uint device, in WaveFormat format, IntPtr callback, IntPtr instance, uint flags);

        [DllImport("winmm.dll")]
        private static extern unsafe uint waveOutPrepareHeader(IntPtr handle, WaveHeader* header, uint size);

        [DllImport("winmm.dll")]
        private static extern unsafe uint waveOutUnprepareHeader(IntPtr handle, WaveHeader* header, uint size);

        [DllImport("winmm.dll")]
        private static extern unsafe uint waveOutWrite(IntPtr handle, WaveHeader* header, uint size);

        [DllImport("winmm.dll")]
        private static extern uint waveOutReset(IntPtr handle);

        [DllImport("winmm.dll")]
        private static extern uint waveOutClose(IntPtr handle);

        [DllImport("winmm.dll")]
        private static extern uint waveOutGetPosition(IntPtr handle, ref WaveTime time, uint size);
    }
}
