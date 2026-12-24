namespace Skmr.Editor.Director.Rules
{
    /// <summary>Splits the text of a rule file into its smallest parts</summary>
    internal class Lexer(string text, List<Problem> problems)
    {
        // Longer symbols first, so that <= is not read as < and =
        private static readonly string[] symbols =
            ["|>", "||", "&&", "..", "<=", ">=", "==", "!=", "<", ">", "=", "!", "+", "-", "*", "/", "(", ")", "{", "}", ",", ":"];

        private readonly List<Token> tokens = [];
        private int index;
        private int line = 1;
        private int lineStart;

        public IReadOnlyList<Token> Read()
        {
            while (index < text.Length) ReadNext();
            Add(TokenKind.NewLine, index);
            Add(TokenKind.End, index);
            return tokens;
        }

        private void ReadNext()
        {
            int start = index;
            char c = text[index];

            if (c == '\n')
            {
                index++;
                Add(TokenKind.NewLine, start);
                line++;
                lineStart = index;
            }
            else if (char.IsWhiteSpace(c))
            {
                index++;
            }
            else if (IsNext("//"))
            {
                Skip(x => x != '\n');
            }
            else if (IsNameStart(c))
            {
                ReadName();
            }
            else if (char.IsAsciiDigit(c))
            {
                ReadNumber();
            }
            else if (c == '"')
            {
                ReadText();
            }
            else if (symbols.FirstOrDefault(IsNext) is { } symbol)
            {
                index += symbol.Length;
                // A line can go on with the next filter
                if (symbol == "|>") while (tokens.Count > 0 && tokens[^1].Kind == TokenKind.NewLine) tokens.RemoveAt(tokens.Count - 1);
                Add(TokenKind.Symbol, start);
            }
            else
            {
                index++;
                problems.Add(new Problem(GetPosition(start), $"Unexpected character '{c}'"));
            }
        }

        // Names of the program consist of several parts, such as Track::Motion
        private void ReadName()
        {
            int start = index;
            Skip(IsNamePart);
            while (IsNext("::") && index + 2 < text.Length && IsNameStart(text[index + 2]))
            {
                index += 2;
                Skip(IsNamePart);
            }
            Add(TokenKind.Name, start);
        }

        // With its unit, such as 1.5min
        private void ReadNumber()
        {
            int start = index;
            Skip(char.IsAsciiDigit);
            // Not for the range 1..5
            if (IsNext(".") && index + 1 < text.Length && char.IsAsciiDigit(text[index + 1]))
            {
                index++;
                Skip(char.IsAsciiDigit);
            }
            Skip(IsNamePart);
            Add(TokenKind.Number, start);
        }

        private void ReadText()
        {
            int start = index;
            index++;
            Skip(x => x is not ('"' or '\n'));
            if (IsNext("\""))
            {
                index++;
                tokens.Add(new Token(TokenKind.Text, text[(start + 1)..(index - 1)], GetPosition(start), start, index));
            }
            else
            {
                problems.Add(new Problem(GetPosition(start), "This text has no closing \""));
            }
        }

        private void Skip(Func<char, bool> condition)
        {
            while (index < text.Length && condition(text[index])) index++;
        }

        private bool IsNext(string symbol) => string.CompareOrdinal(text, index, symbol, 0, symbol.Length) == 0;
        private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_';
        private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c == '_';

        private Position GetPosition(int start) => new(line, start - lineStart + 1);
        private void Add(TokenKind kind, int start) => tokens.Add(new Token(kind, text[start..index], GetPosition(start), start, index));
    }
}
