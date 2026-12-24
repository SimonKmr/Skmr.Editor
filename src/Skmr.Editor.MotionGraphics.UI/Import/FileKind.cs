using System.IO;

namespace Skmr.Editor.MotionGraphics.UI.Import
{
    public enum FileKind { Other, Script, Picture, Video, Audio }

    public static class FileKinds
    {
        public static FileKind Get(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".md" or ".markdown" or ".txt" => FileKind.Script,
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp" => FileKind.Picture,
            ".mp4" or ".mkv" or ".mov" or ".m4v" => FileKind.Video,
            ".wav" or ".mp3" or ".m4a" or ".aac" or ".flac" or ".ogg" => FileKind.Audio,
            _ => FileKind.Other,
        };
    }
}
