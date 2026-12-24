using Avalonia.Controls;
using Skmr.Editor.MotionGraphics.UI.Files;

namespace Skmr.Editor.MotionGraphics.UI.Views.Files
{
    /// <summary>
    /// The right side of the page for one kind of items. A new kind only needs a new panel in <see cref="ScriptPage"/>.
    /// </summary>
    internal interface IItemPanel
    {
        /// <returns>null if the item belongs to another panel</returns>
        Control? Create(ScriptItem item);
    }
}
