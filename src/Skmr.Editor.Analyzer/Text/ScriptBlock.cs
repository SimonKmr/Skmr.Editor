namespace Skmr.Editor.Analyzer.Text
{
    /// <summary>A part of a script, in the order in which it is written</summary>
    public abstract record ScriptBlock;

    /// <param name="Level">Number of # in front of it, from 1 to 6</param>
    public record ScriptHeading(int Level, string Text) : ScriptBlock;

    /// <summary>Text between two empty lines, which is spoken without a break</summary>
    public record ScriptPassage(string Text) : ScriptBlock;

    /// <summary>A file that is shown inside of the text, for example a picture</summary>
    /// <param name="Link">Path, name or address, as it was written</param>
    public record ScriptFile(string Link) : ScriptBlock;
}
