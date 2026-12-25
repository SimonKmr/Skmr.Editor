using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Files
{
    public enum FileKind { Other, Script, Picture, Video, Audio }

    public static class FileKinds
    {
        private static readonly Dictionary<FileKind, string[]> extensions = new()
        {
            [FileKind.Script] = [".md", ".markdown", ".txt"],
            [FileKind.Picture] = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"],
            [FileKind.Video] = [".mp4", ".mkv", ".mov", ".m4v", ".3gp", ".f4v", ".webm"],
            // Not all of them can be read, but it would be confusing if they were missing
            [FileKind.Audio] = [".wav", ".m4a", ".mp3", ".aac", ".flac", ".ogg"],
        };

        public static IEnumerable<string> AllExtensions => extensions.Values.SelectMany(x => x);

        public static IReadOnlyList<string> GetExtensions(FileKind kind) => extensions[kind];

        public static FileKind Get(string path)
        {
            var extension = Path.GetExtension(path);
            return extensions.FirstOrDefault(x => x.Value.Contains(extension, StringComparer.OrdinalIgnoreCase)).Key;
        }
    }
}
