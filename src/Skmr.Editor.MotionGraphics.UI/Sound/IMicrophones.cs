using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Skmr.Editor.MotionGraphics.UI.Sound
{
    /// <summary>Called by another thread with the next samples of a single channel</summary>
    public delegate void SamplesReceived(ReadOnlySpan<short> samples);

    /// <summary>The devices with which sound can be recorded</summary>
    public interface IMicrophones
    {
        /// <summary>Why nothing can be recorded on this computer, null if it is possible</summary>
        string? Problem { get; }

        /// <summary>The ones that are connected now</summary>
        IReadOnlyList<string> GetNames();

        /// <param name="name">null for the default one</param>
        /// <returns>Records until it is disposed. Afterwards nothing is received anymore.</returns>
        /// <exception cref="Win32Exception">The microphone can not be used</exception>
        IDisposable Open(string? name, int sampleRate, SamplesReceived received);
    }

    internal class WindowsMicrophones : IMicrophones
    {
        public string? Problem => OperatingSystem.IsWindows() ? null : "Recording is only possible on Windows";
        public IReadOnlyList<string> GetNames() => OperatingSystem.IsWindows() ? WaveInput.GetDevices() : [];
        public IDisposable Open(string? name, int sampleRate, SamplesReceived received) => new WaveInput(name, sampleRate, received);
    }
}
