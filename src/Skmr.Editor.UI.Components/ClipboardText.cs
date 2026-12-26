using Avalonia;
using Avalonia.Controls;
using System;
using System.Threading.Tasks;

namespace Skmr.Editor.UI.Components
{
    /// <summary>The clipboard belongs to all programs. While another one uses it nothing can be copied, which must not end the program.</summary>
    public static class ClipboardText
    {
        /// <returns>false if it was not possible</returns>
        public static async Task<bool> TrySet(Visual owner, string text)
        {
            if (TopLevel.GetTopLevel(owner)?.Clipboard is not { } clipboard) return false;
            try
            {
                await clipboard.SetTextAsync(text);
                return true;
            }
            catch (Exception)
            {
                // A different one on every system
                return false;
            }
        }

        /// <returns>null if there is no text, or if it can not be read</returns>
        public static async Task<string?> TryGet(Visual owner)
        {
            if (TopLevel.GetTopLevel(owner)?.Clipboard is not { } clipboard) return null;
            try
            {
                return await clipboard.GetTextAsync();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
