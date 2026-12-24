using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Writing.Markdown
{
    /// <summary>A part of a document that stands below the previous one</summary>
    public abstract record MarkdownBlock
    {
        /// <summary>The lines from which it was read</summary>
        public string Source { get; init; } = "";
    }

    /// <param name="Level">From 1 to 6</param>
    public record MarkdownHeading(int Level, string Text) : MarkdownBlock;

    /// <param name="Text">Can contain the formats of <see cref="MarkdownInlines"/>, \n where a new line was demanded</param>
    public record MarkdownParagraph(string Text) : MarkdownBlock;

    public record MarkdownCode(string Language, string Text) : MarkdownBlock;
    public record MarkdownQuote(IReadOnlyList<MarkdownBlock> Blocks) : MarkdownBlock;
    public record MarkdownDivider : MarkdownBlock;

    /// <param name="FirstNumber">null for points</param>
    public record MarkdownList(int? FirstNumber, IReadOnlyList<MarkdownItem> Items) : MarkdownBlock;

    /// <param name="IsDone">null if it is no task</param>
    public record MarkdownItem(bool? IsDone, IReadOnlyList<MarkdownBlock> Blocks);
}
