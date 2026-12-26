using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Skmr.Editor.Material.Files
{
    /// <summary>
    /// Remembers what was calculated for a file, on this computer and for all programs. It can always be calculated again,
    /// therefore nothing here ever fails, and what was not used for the longest time is deleted.
    /// </summary>
    /// <param name="name">Of its folder</param>
    /// <param name="extension">With a dot</param>
    /// <param name="version">Has to change when other values are calculated, or when they are saved in another way</param>
    /// <param name="maximumSize">In bytes</param>
    public class LocalCache(string name, string extension, int version, long maximumSize)
    {
        private readonly object cleaning = new();

        // Saved since the last time, looking for old files takes a moment if there are many of them
        private long size = maximumSize;

        /// <summary>For the programs. null if the system has no place for it</summary>
        public static string? DefaultFolder => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create) is { Length: > 0 } folder
            ? Path.Combine(folder, "Skmr.Editor") : null;

        /// <summary>null as long as nothing is remembered</summary>
        public static string? Folder { get; set; }

        /// <summary>Changes with the file, but not when it is moved to another folder.</summary>
        /// <param name="detail">What it is, if there are several entries for the same file</param>
        /// <returns>For the other methods, null if nothing can be remembered</returns>
        public string? GetEntry(string file, string detail)
        {
            if (Folder is not { } folder) return null;
            try
            {
                var info = new FileInfo(file);
                var key = $"{version}|{info.Name}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{detail}";
                return Path.Combine(folder, name, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + extension);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <returns>null if it is not known</returns>
        public byte[]? TryRead(string entry)
        {
            byte[] data;
            try
            {
                if (!File.Exists(entry)) return null;
                data = File.ReadAllBytes(entry);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
            try
            {
                // It is used
                File.SetLastWriteTimeUtc(entry, DateTime.UtcNow);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return data;
        }

        /// <param name="entry">Has to be the same before and after the calculation, otherwise the file changed meanwhile</param>
        public void TrySave(string entry, byte[] data)
        {
            // Both programs can save the same one
            var temporary = $"{entry}.{Guid.NewGuid():N}.part";
            try
            {
                var folder = Path.GetDirectoryName(entry)!;
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(temporary, data);
                File.Move(temporary, entry, true);
                lock (cleaning)
                {
                    size += data.Length;
                    if (size < maximumSize / 100) return;
                    size = 0;
                    DeleteOldest(folder);
                }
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

        private void DeleteOldest(string folder)
        {
            var directory = new DirectoryInfo(folder);
            // The program was closed while it was saving
            foreach (var file in directory.GetFiles($"*{extension}.*.part").Where(x => x.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))) file.Delete();

            var total = 0L;
            foreach (var file in directory.GetFiles("*" + extension).OrderByDescending(x => x.LastWriteTimeUtc))
            {
                total += file.Length;
                if (total > maximumSize) file.Delete();
            }
        }
    }
}
