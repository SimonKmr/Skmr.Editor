using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.Sound
{
    /// <summary>Plays sound on macOS.</summary>
    internal sealed unsafe class AudioQueueOutput : ISoundOutput
    {
        //https://developer.apple.com/documentation/audiotoolbox/audio-queue-services
        private const string Library = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
        private const uint LinearPcm = 0x6C70636D; // lpcm
        private const uint IsFloat = 1, IsPacked = 8;

        // Enough to continue during short interruptions, changes are audible after this time
        private const int BufferCount = 6;
        private const int BuffersPerSecond = 50;

        private readonly Action<float[]> fill;
        private readonly float[] samples;
        private readonly object queueLock = new();
        private readonly GCHandle self;
        private IntPtr queue;
        private volatile bool isStopped;

        public AudioQueueOutput(int sampleRate, Action<float[]> fill)
        {
            this.fill = fill;
            samples = new float[sampleRate / BuffersPerSecond * SoundOutput.Channels];
            const uint frameSize = SoundOutput.Channels * sizeof(float);
            var format = new StreamFormat
            {
                SampleRate = sampleRate,
                Format = LinearPcm,
                Flags = IsFloat | IsPacked,
                BytesPerPacket = frameSize,
                FramesPerPacket = 1,
                BytesPerFrame = frameSize,
                Channels = SoundOutput.Channels,
                BitsPerChannel = sizeof(float) * 8,
            };

            self = GCHandle.Alloc(this);
            // Without a run loop the queue uses its own thread
            var status = AudioQueueNewOutput(format, &OnBufferPlayed, GCHandle.ToIntPtr(self), IntPtr.Zero, IntPtr.Zero, 0, out queue);
            if (status != 0) queue = IntPtr.Zero;
            for (int i = 0; i < BufferCount && status == 0; i++)
            {
                status = AudioQueueAllocateBuffer(queue, (uint)samples.Length * sizeof(float), out var buffer);
                if (status == 0) Fill(queue, buffer);
            }
            if (status == 0) status = AudioQueueStart(queue, IntPtr.Zero);
            if (status == 0) return;

            Close();
            throw new SoundDeviceException($"The sound device could not be opened (error {status})");
        }

        public long Position
        {
            get
            {
                lock (queueLock)
                {
                    // Fails until the device has started
                    return queue != IntPtr.Zero && AudioQueueGetCurrentTime(queue, IntPtr.Zero, out var time, IntPtr.Zero) == 0 ? Math.Max(0, (long)time.SampleTime) : 0;
                }
            }
        }

        [UnmanagedCallersOnly]
        private static void OnBufferPlayed(IntPtr user, IntPtr queue, QueueBuffer* buffer)
        {
            var output = (AudioQueueOutput)GCHandle.FromIntPtr(user).Target!;
            if (!output.isStopped) output.Fill(queue, buffer);
        }

        private void Fill(IntPtr target, QueueBuffer* buffer)
        {
            fill(samples);
            samples.CopyTo(new Span<float>((void*)buffer->Data, samples.Length));
            buffer->Size = (uint)samples.Length * sizeof(float);
            AudioQueueEnqueueBuffer(target, buffer, 0, IntPtr.Zero);
        }

        // Waits for the thread of the queue, afterwards it is not called anymore
        private void Close()
        {
            lock (queueLock)
            {
                if (queue != IntPtr.Zero) AudioQueueDispose(queue, 1);
                queue = IntPtr.Zero;
            }
            self.Free();
        }

        /// <summary>Returns immediately, the queue is closed by another thread.</summary>
        public void Dispose()
        {
            if (isStopped) return;
            isStopped = true;
            Task.Run(Close);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StreamFormat
        {
            public double SampleRate;
            public uint Format;
            public uint Flags;
            public uint BytesPerPacket;
            public uint FramesPerPacket;
            public uint BytesPerFrame;
            public uint Channels;
            public uint BitsPerChannel;
            public uint Reserved;
        }

        // Only the beginning, the queue creates them
        [StructLayout(LayoutKind.Sequential)]
        private struct QueueBuffer
        {
            public uint Capacity;
            public IntPtr Data;
            public uint Size;
        }

        // Only the first value is needed
        [StructLayout(LayoutKind.Sequential, Size = 64)]
        private struct TimeStamp
        {
            public double SampleTime;
        }

        [DllImport(Library)]
        private static extern int AudioQueueNewOutput(in StreamFormat format, delegate* unmanaged<IntPtr, IntPtr, QueueBuffer*, void> callback, IntPtr user, IntPtr runLoop, IntPtr runLoopMode, uint flags, out IntPtr queue);

        [DllImport(Library)]
        private static extern int AudioQueueAllocateBuffer(IntPtr queue, uint size, out QueueBuffer* buffer);

        [DllImport(Library)]
        private static extern int AudioQueueEnqueueBuffer(IntPtr queue, QueueBuffer* buffer, uint packetCount, IntPtr packets);

        [DllImport(Library)]
        private static extern int AudioQueueStart(IntPtr queue, IntPtr startTime);

        [DllImport(Library)]
        private static extern int AudioQueueGetCurrentTime(IntPtr queue, IntPtr timeline, out TimeStamp time, IntPtr discontinuity);

        [DllImport(Library)]
        private static extern int AudioQueueDispose(IntPtr queue, byte immediate);
    }
}
