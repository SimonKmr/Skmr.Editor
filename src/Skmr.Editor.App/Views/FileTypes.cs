using Avalonia.Platform.Storage;
using Skmr.Editor.App.Files;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Views
{
    internal static class FileTypes
    {
        public static FilePickerFileType Videos { get; } = Create("Videos", FileKinds.GetExtensions(FileKind.Video));

        /// <summary>Everything that can be a part of a project</summary>
        public static FilePickerFileType All { get; } = Create("Videos, sounds, pictures and scripts", FileKinds.AllExtensions);

        private static FilePickerFileType Create(string name, IEnumerable<string> extensions) => new(name) { Patterns = extensions.Select(x => "*" + x).ToArray() };
    }
}
