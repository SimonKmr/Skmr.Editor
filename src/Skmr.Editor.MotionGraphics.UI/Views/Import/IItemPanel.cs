using Avalonia.Controls;
using Skmr.Editor.MotionGraphics.UI.Import;

namespace Skmr.Editor.MotionGraphics.UI.Views.Import
{
    /// <summary>
    /// The right side of the page for one kind of items. A new kind only needs a new panel in <see cref="ImportControl"/>.
    /// </summary>
    internal interface IItemPanel
    {
        /// <returns>null if the item belongs to another panel</returns>
        Control? Create(ImportItem item);
    }
}
