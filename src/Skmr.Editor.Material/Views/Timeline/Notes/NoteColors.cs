using Avalonia.Media;
using Avalonia.Media.Immutable;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.Views.Timeline.Notes
{
    /// <summary>The colors in which markers and segments are shown</summary>
    public static class NoteColors
    {
        private static readonly Dictionary<NoteColor, IBrush> fills = Enum.GetValues<NoteColor>()
            .ToDictionary(x => x, x => (IBrush)new ImmutableSolidColorBrush(((ISolidColorBrush)Get(x)).Color, 0.45));

        public static IBrush Get(NoteColor color) => color switch
        {
            NoteColor.Green => Palette.GraphicAccent,
            NoteColor.Blue => Palette.Accent,
            NoteColor.Orange => Palette.Snap,
            NoteColor.Red => Palette.Error,
            NoteColor.Purple => Palette.Keyword,
            _ => Palette.DimText,
        };

        /// <summary>Darker, light text can be read on it</summary>
        public static IBrush GetFill(NoteColor color) => fills[color];
    }
}
