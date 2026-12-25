using Avalonia;
using Avalonia.Media;
using System;

namespace Skmr.Editor.UI.Components.Text
{
    /// <summary>A wrong part of the text, it is underlined</summary>
    /// <param name="Message">Shown below the mouse</param>
    public record TextMark(TextRange Range, string Message);

    /// <summary>Something at the right side of a line, for example what it results in. It is hidden where the text needs the space.</summary>
    /// <param name="Line">Index of the line</param>
    /// <param name="Rows">Its height in lines, only as many as there are</param>
    public record TextNote(int Line, double Width, Action<DrawingContext, Rect> Draw, int Rows = 1);
}
