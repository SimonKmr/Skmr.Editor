using Avalonia.Controls;
using Avalonia.Input;
using Skmr.Editor.Material.Files;
using System;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>
    /// Shows the opened file if it has the right kind. A new kind of file only needs a new page in <see cref="FilesControl"/>.
    /// </summary>
    public interface IFilePage
    {
        FileKind Kind { get; }

        /// <summary>Always the same control, it is only visible while a file of its kind is opened</summary>
        Control Content { get; }

        /// <returns>What a key does while the page is visible, null for nothing</returns>
        Action? GetCommand(Key key, bool isShift) => null;
    }
}
