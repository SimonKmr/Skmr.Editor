using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Material.Files;
using System;
using System.Threading;

namespace Skmr.Editor.Material.Sound
{
    /// <summary>Remembers the waveforms of all files, because the whole sound has to be decoded for them.</summary>
    public static class WaveformCache
    {
        // About 1.4 MB for an hour
        private static readonly LocalCache cache = new("Waveforms", ".waveform", 1, 500_000_000);

        // Decoding them again is fast enough
        private static readonly TimeSpan shortest = TimeSpan.FromSeconds(10);

        /// <summary>Reads the waveform if it is known, otherwise the whole file is decoded.</summary>
        /// <param name="path">Of the file</param>
        /// <param name="track">Index of the sound in it</param>
        /// <param name="progressed">Called on the same thread</param>
        public static void Load(Waveform waveform, AudioFile file, string path, int track, Action progressed, CancellationToken token)
        {
            var entry = file.Duration < shortest ? null : GetEntry(file, path, track);
            if (entry is not null && cache.TryRead(entry) is { } data && waveform.TryRead(data))
            {
                progressed();
                return;
            }
            waveform.Load(file, progressed, token);
            // It can have changed meanwhile, for example because it is still being recorded
            if (entry is not null && entry == GetEntry(file, path, track)) cache.TrySave(entry, waveform.Save());
        }

        private static string? GetEntry(AudioFile file, string path, int track)
        {
            var entry = cache.GetEntry(path, $"{track}");
            try
            {
                // Otherwise it was replaced after it was opened
                return entry is not null && AudioFile.Open(path, track) == file ? entry : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
