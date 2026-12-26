using Skmr.Editor.Material.Sound;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace Skmr.Editor.App.Sound
{
    /// <summary>
    /// Records a single channel with a device of Windows until it is disposed.
    /// </summary>
    internal sealed class WaveInput : IDisposable
    {
        //https://learn.microsoft.com/windows/win32/multimedia/waveform-functions
        private const int Channels = 1;

        // Together 5 seconds. Writing the file can take long, for example on a network drive, and nothing can be recorded again.
        private const int BufferCount = 250;
        private const int BuffersPerSecond = 50;

        private const uint DefaultDevice = uint.MaxValue;
        private const uint EventCallback = 0x00050000;
        private const uint HeaderIsDone = 1;

        // Error codes
        private const uint DeviceIsUsed = 4;
        private const uint NoDriver = 6;
        private const uint WrongDevice = 2;

        private readonly SamplesReceived received;
        private readonly AutoResetEvent bufferFilled = new(false);
        private readonly Thread thread;
        private readonly int bufferSize;
        private readonly IntPtr handle;
        private volatile bool isStopped;

        /// <param name="name">null for the default device</param>
        /// <exception cref="Win32Exception">The device can not be used</exception>
        public WaveInput(string? name, int sampleRate, SamplesReceived received)
        {
            this.received = received;
            bufferSize = sampleRate / BuffersPerSecond * Channels * sizeof(short);

            var device = DefaultDevice;
            if (name is not null)
            {
                var index = GetDevices().IndexOf(name);
                if (index < 0) throw new Win32Exception($"{name} is not connected anymore");
                device = (uint)index;
            }
            var status = waveInOpen(out handle, device, WaveFormat.Create(sampleRate, Channels), bufferFilled.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, EventCallback);
            if (status != 0)
            {
                bufferFilled.Dispose();
                throw new Win32Exception(status switch
                {
                    WrongDevice or NoDriver => "There is no microphone",
                    DeviceIsUsed => "The microphone is used by another program",
                    // Also if it is forbidden in the settings of Windows
                    _ => $"The microphone could not be opened (error {status}). Desktop apps need access to it in the privacy settings of Windows.",
                });
            }

            thread = new Thread(Record) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Microphone" };
            thread.Start();
        }

        /// <summary>Their position is the number of the device. Windows shortens long names, the same ones get a number.</summary>
        public static List<string> GetDevices()
        {
            var result = new List<string>();
            var count = waveInGetNumDevs();
            for (uint i = 0; i < count; i++)
            {
                var name = waveInGetDevCaps(i, out var device, (uint)Marshal.SizeOf<WaveInputDevice>()) == 0 ? device.Name : "Microphone";
                var unique = name;
                for (int number = 2; result.Contains(unique); number++) unique = $"{name} ({number})";
                result.Add(unique);
            }
            return result;
        }

        private unsafe void Record()
        {
            var headerSize = (uint)sizeof(WaveHeader);
            var headers = (WaveHeader*)NativeMemory.AllocZeroed(BufferCount, headerSize);
            var data = (byte*)NativeMemory.AllocZeroed(BufferCount, (nuint)bufferSize);

            bool Add(int i)
            {
                headers[i] = new WaveHeader { Data = (IntPtr)(data + i * bufferSize), Size = (uint)bufferSize };
                return waveInPrepareHeader(handle, headers + i, headerSize) == 0 && waveInAddBuffer(handle, headers + i, headerSize) == 0;
            }
            // The device writes to the header at any time
            bool IsDone(int i) => (Volatile.Read(ref headers[i].Flags) & HeaderIsDone) != 0;
            void Receive(int i)
            {
                var count = (int)Math.Min(headers[i].RecordedSize, (uint)bufferSize) / sizeof(short);
                if (count > 0) received(new ReadOnlySpan<short>((void*)headers[i].Data, count));
            }

            var isWorking = true;
            for (int i = 0; i < BufferCount; i++) isWorking &= Add(i);
            isWorking &= waveInStart(handle) == 0;

            // The buffers are always filled in the same order. Without a device nothing is received anymore, which is recognized outside.
            var next = 0;
            while (!isStopped)
            {
                if (!isWorking || !IsDone(next))
                {
                    bufferFilled.WaitOne(100);
                    continue;
                }
                Receive(next);
                waveInUnprepareHeader(handle, headers + next, headerSize);
                isWorking = Add(next);
                next = (next + 1) % BufferCount;
            }

            // The current buffer is completed, the last word is in it
            waveInStop(handle);
            for (int i = 0; isWorking && i < BufferCount && IsDone(next); i++, next = (next + 1) % BufferCount) Receive(next);
            waveInReset(handle);
            for (int i = 0; i < BufferCount; i++) waveInUnprepareHeader(handle, headers + i, headerSize);
            waveInClose(handle);
            NativeMemory.Free(headers);
            NativeMemory.Free(data);
            bufferFilled.Dispose();
        }

        /// <summary>Waits for the last samples.</summary>
        public void Dispose()
        {
            isStopped = true;
            thread.Join();
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WaveInputDevice
        {
            public ushort Manufacturer;
            public ushort Product;
            public uint DriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Name;
            public uint Formats;
            public ushort Channels;
            public ushort Reserved;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll", EntryPoint = "waveInGetDevCapsW", CharSet = CharSet.Unicode)]
        private static extern uint waveInGetDevCaps(nuint device, out WaveInputDevice result, uint size);

        [DllImport("winmm.dll")]
        private static extern uint waveInOpen(out IntPtr handle, uint device, in WaveFormat format, IntPtr callback, IntPtr instance, uint flags);

        [DllImport("winmm.dll")]
        private static extern unsafe uint waveInPrepareHeader(IntPtr handle, WaveHeader* header, uint size);

        [DllImport("winmm.dll")]
        private static extern unsafe uint waveInUnprepareHeader(IntPtr handle, WaveHeader* header, uint size);

        [DllImport("winmm.dll")]
        private static extern unsafe uint waveInAddBuffer(IntPtr handle, WaveHeader* header, uint size);

        [DllImport("winmm.dll")]
        private static extern uint waveInStart(IntPtr handle);

        [DllImport("winmm.dll")]
        private static extern uint waveInStop(IntPtr handle);

        [DllImport("winmm.dll")]
        private static extern uint waveInReset(IntPtr handle);

        [DllImport("winmm.dll")]
        private static extern uint waveInClose(IntPtr handle);
    }
}
