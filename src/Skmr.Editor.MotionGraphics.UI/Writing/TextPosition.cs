using System;

namespace Skmr.Editor.MotionGraphics.UI.Writing
{
    /// <summary>A place between two characters, both numbers start at 0</summary>
    public readonly record struct TextPosition(int Line, int Column) : IComparable<TextPosition>
    {
        public int CompareTo(TextPosition other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);

        public static bool operator <(TextPosition a, TextPosition b) => a.CompareTo(b) < 0;
        public static bool operator >(TextPosition a, TextPosition b) => a.CompareTo(b) > 0;
        public static bool operator <=(TextPosition a, TextPosition b) => a.CompareTo(b) <= 0;
        public static bool operator >=(TextPosition a, TextPosition b) => a.CompareTo(b) >= 0;
    }

    public readonly record struct TextRange(TextPosition Start, TextPosition End)
    {
        public bool IsEmpty => Start == End;

        /// <summary>The positions can have any order.</summary>
        public static TextRange Between(TextPosition a, TextPosition b) => a <= b ? new(a, b) : new(b, a);
    }
}
