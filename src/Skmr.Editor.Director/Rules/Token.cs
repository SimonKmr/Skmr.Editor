namespace Skmr.Editor.Director.Rules
{
    internal enum TokenKind { Name, Number, Text, Symbol, NewLine, End }

    /// <param name="Text">As written in the file, but the content for <see cref="TokenKind.Text"/></param>
    /// <param name="Start">Index in the whole file</param>
    /// <param name="End">Index after the last character</param>
    internal record Token(TokenKind Kind, string Text, Position Position, int Start, int End)
    {
        public bool Is(string text) => Kind is TokenKind.Name or TokenKind.Symbol && Text == text;

        public string Description => Kind is TokenKind.NewLine or TokenKind.End ? "the end of the line" : $"'{Text}'";
    }
}
