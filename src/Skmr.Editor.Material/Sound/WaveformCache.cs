using Skmr.Editor.Engine.Audio;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Skmr.Editor.Material.Sound
{
    /// <summary>
    /// Remembers the waveforms of all files, because the whole sound has to be decoded for them. They can always be created again,
    /// therefore nothing here ever fails, and the oldest ones are deleted.
    /// </summary>
    public static class WaveformCache
    {
        // About 1.4 MB for an hour
        private const long MaximumSize = 500_000_000;

        // Has to change when other values are calculated, or when they are saved in another way
        private const int Version = 1;
        private const string Extension = ".waveform";

        // Decoding them again is fast enough
        private static readonly TimeSpan shortest = TimeSpan.FromSeconds(10);
        private static readonly object cleaning = new();

        /// <summary>For the programs, not for the project. null if the system has no place for it</summary>
        public static string? DefaultFolder => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create) is { Length: > 0 } folder
            ? Path.Combine(folder, "Skmr.Editor", "Waveforms") : null;

        /// <summary>null as long as nothing is remembered</summary>
        public static string? Folder { get; set; }

        /// <summary>Reads the waveform if it is known, otherwise the whole file is decoded.</summary>
        /// <param name="path">Of the file</param>
        /// <param name="track">Index of the sound in it</param>
        /// <param name="progressed">Called on the same thread</param>
        public static void Load(Waveform waveform, AudioFile file, string path, int track, Action progressed, CancellationToken token)
        {
            var entry = file.Duration < shortest ? null : GetEntry(file, path, track);
            if (entry is not null && TryRead(waveform, entry))
            {
                progressed();
                return;
            }
            waveform.Load(file, progressed, token);
            // It can have changed meanwhile, for example because it is still being recorded
            if (entry is not null && entry == GetEntry(file, path, track)) TrySave(waveform, entry);
        }

        // Files keep their waveform when they are moved to another folder
        private static string? GetEntry(AudioFile file, string path, int track)
        {
            if (Folder is not { } folder) return null;
            try
            {
                var info = new FileInfo(path);
                var key = $"{Version}|{info.Name}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{track}";
                // Otherwise it was replaced after it was opened
                if (AudioFile.Open(path, track) != file) return null;
                return Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + Extension);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool TryRead(Waveform waveform, string entry)
        {
            try
            {
                if (!File.Exists(entry) || !waveform.TryRead(File.ReadAllBytes(entry))) return false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
            try
            {
                // The ones that were not used for the longest time are deleted first
                File.SetLastWriteTimeUtc(entry, DateTime.UtcNow);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return true;
        }

        private static void TrySave(Waveform waveform, string entry)
        {
            // Both programs can save the same one
            var temporary = $"{entry}.{Guid.NewGuid():N}.part";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(entry)!);
                File.WriteAllBytes(temporary, waveform.Save());
                File.Move(temporary, entry, true);
                lock (cleaning) DeleteOldest(Path.GetDirectoryName(entry)!);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException) { }
            }
        }

        private static void DeleteOldest(string folder)
        {
            var directory = new DirectoryInfo(folder);
            // The program was closed while it was saving
            foreach (var file in directory.GetFiles($"*{Extension}.*.part").Where(x => x.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))) file.Delete();

            var size = 0L;
            foreach (var file in directory.GetFiles("*" + Extension).OrderByDescending(x => x.LastWriteTimeUtc))
            {
                size += file.Length;
                if (size > MaximumSize) file.Delete();
            }
        }
    }
}
