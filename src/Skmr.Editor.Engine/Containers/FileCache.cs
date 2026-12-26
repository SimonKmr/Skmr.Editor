using System.Collections.Concurrent;

namespace Skmr.Editor.Engine.Containers
{
    /// <summary>
    /// Opens every file only once while it is in use. A file that was changed is opened again.
    /// </summary>
    internal class FileCache<T>(Func<string, T> open) where T : class
    {
        private readonly ConcurrentDictionary<(string, long, DateTime), WeakReference<T>> files = new();

        public T Open(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("The file does not exist", path);

            var key = (info.FullName, info.Length, info.LastWriteTimeUtc);
            if (files.TryGetValue(key, out var reference) && reference.TryGetTarget(out var file)) return file;

            foreach (var (oldKey, old) in files)
            {
                if (!old.TryGetTarget(out _)) files.TryRemove(oldKey, out _);
            }

            file = Read(() => open(path));
            files[key] = new WeakReference<T>(file);
            return file;
        }

        /// <exception cref="InvalidDataException">The file is damaged</exception>
        public static T Read(Func<T> read)
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is EndOfStreamException or ArgumentException or IndexOutOfRangeException or OverflowException)
            {
                throw new InvalidDataException("The file is damaged", e);
            }
        }

        public static bool IsMatroska(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> signature = stackalloc byte[4];
            return stream.ReadAtLeast(signature, 4, throwOnEndOfStream: false) == 4 && signature.SequenceEqual<byte>([0x1A, 0x45, 0xDF, 0xA3]);
        }
    }
}
