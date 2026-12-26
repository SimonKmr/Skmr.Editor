using System;

namespace Skmr.Editor.Material.Sound
{
    /// <summary>Plays stereo sound on the default device until it is disposed. Every operating system has its own one, see <see cref="SoundOutput"/>.</summary>
    public interface ISoundOutput : IDisposable
    {
        /// <summary>Samples per channel that were audible so far. Reading it never waits for the device. It stops when the device is gone</summary>
        long Position { get; }
    }

    /// <summary>There is no device for sound, or it can not be used</summary>
    public class SoundDeviceException(string message, Exception? inner = null) : Exception(message, inner);

    public static class SoundOutput
    {
        public const int Channels = 2;

        /// <param name="fill">Called by another thread to receive the next interleaved samples between -1 and 1</param>
        /// <exception cref="SoundDeviceException"/>
        public static ISoundOutput Open(int sampleRate, Action<float[]> fill)
        {
            try
            {
                if (OperatingSystem.IsWindows()) return new WaveOutput(sampleRate, fill);
                if (OperatingSystem.IsMacOS()) return new AudioQueueOutput(sampleRate, fill);
                return new PulseOutput(sampleRate, fill);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                throw new SoundDeviceException(OperatingSystem.IsLinux() ? "Sound needs PulseAudio or PipeWire (libpulse-simple)" : "Sound is not available on this system", e);
            }
        }
    }
}
