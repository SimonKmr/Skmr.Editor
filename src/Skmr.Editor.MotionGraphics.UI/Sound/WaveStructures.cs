using System;
using System.Runtime.InteropServices;

namespace Skmr.Editor.MotionGraphics.UI.Sound
{
    // For the functions of Windows that play and record sound
    //https://learn.microsoft.com/windows/win32/multimedia/waveform-structures

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct WaveFormat
    {
        private const ushort Pcm = 1;

        public ushort Format;
        public ushort Channels;
        public uint SampleRate;
        public uint BytesPerSecond;
        public ushort BytesPerFrame;
        public ushort BitsPerSample;
        public ushort ExtraSize;

        /// <summary>Samples with 16 bits</summary>
        public static WaveFormat Create(int sampleRate, int channels) => new()
        {
            Format = Pcm,
            Channels = (ushort)channels,
            SampleRate = (uint)sampleRate,
            BytesPerSecond = (uint)(sampleRate * channels * sizeof(short)),
            BytesPerFrame = (ushort)(channels * sizeof(short)),
            BitsPerSample = sizeof(short) * 8,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WaveHeader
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
}
