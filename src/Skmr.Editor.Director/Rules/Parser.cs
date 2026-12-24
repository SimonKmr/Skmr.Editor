using System.Globalization;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>
    /// Recognizes the statements of a rule file. The methods follow the grammar in RULES.md. After an error it goes on
    /// with the next statement, so that all errors are found at once.
    /// </summary>
    internal class Parser(IReadOnlyList<Token> tokens, List<Problem> problems)
    {
        private int index;

        /// <summary>All names that are defined, also in statements with an error</summary>
        public List<string> DefinedNames { get; } = [];

        private Token Current => tokens[index];
        private Token Next() => tokens[index++];

        private bool Accept(string text)
        {
            if (!Current.Is(text)) return false;
            index++;
            return true;
        }

        private void Expect(string text)
        {
            if (!Accept(text)) throw Unexpected($"'{text}'");
        }

        private RuleException Unexpected(string expected) => new(Current.Position, $"Expected {expected}, found {Current.Description}");

        public IReadOnlyList<StatementSyntax> ReadFile()
        {
            var statements = new List<StatementSyntax>();
            while (SkipNewLines().Kind != TokenKind.End) Try(() => statements.Add(ReadStatement()));
            return statements;
        }

        private StatementSyntax ReadStatement()
        {
            if (Accept("var")) return ReadVariable();
            if (Accept("track")) return ReadTrack();
            if (Accept("scene")) return ReadScene();
            throw Unexpected("var, track or scene");
        }

        // After an error the rest of the statement is skipped, together with its block
        private void Try(Action read)
        {
            int start = index;
            try
            {
                read();
            }
            catch (RuleException e)
            {
                // Usually only the result of the first one in this line
                if (problems.All(x => x.Position.Line != e.Problem.Position.Line)) problems.Add(e.Problem);
                int depth = 0;
                for (int i = start; i < index; i++) depth += GetDepth(tokens[i]);
                if (index == start && Accept("}")) return;
                while (Current.Kind != TokenKind.End && (depth > 0 || Current.Kind != TokenKind.NewLine && !Current.Is("}"))) depth += GetDepth(Next());
            }
        }

        private static int GetDepth(Token token) => token.Is("{") ? 1 : token.Is("}") ? -1 : 0;

        private Token SkipNewLines()
        {
            while (Current.Kind == TokenKind.NewLine) index++;
            return Current;
        }

        private void ExpectEndOfLine()
        {
            if (Current.Kind != TokenKind.NewLine && !Current.Is("}")) throw Unexpected("the end of the line");
        }

        private Token ReadNewName()
        {
            if (Current.Kind != TokenKind.Name) throw Unexpected("a name");
            if (Current.Text.Contains("::")) throw new RuleException(Current.Position, $"'{Current.Text}' can not be defined, names with :: come from the program");
            DefinedNames.Add(Current.Text);
            return Next();
        }

        private VariableSyntax ReadVariable()
        {
            string? label = null;
            if (Accept("("))
            {
                if (Current.Kind != TokenKind.Text) throw Unexpected("a text in \"\"");
                label = Next().Text;
                Expect(")");
            }
            var name = ReadNewName();
            Expect(":");
            if (Current.Kind != TokenKind.Name) throw Unexpected("a type");
            var type = Next();
            Expect("=");

            int start = Current.Start;
            var value = ReadLiteral();
            int end = tokens[index - 1].End;

            LiteralSyntax? minimum = null, maximum = null;
            if (Accept("in"))
            {
                minimum = ReadLiteral();
                Expect("..");
                maximum = ReadLiteral();
            }
            ExpectEndOfLine();
            return new VariableSyntax(name, label, type, value, minimum, maximum, start, end);
        }

        private LiteralSyntax ReadLiteral()
        {
            var position = Current.Position;
            var isNegative = Accept("-");
            if (ReadPrimary() is not LiteralSyntax literal) throw new RuleException(position, "A fixed value such as 3, 0.5, 2s or true is needed here");
            return isNegative ? new LiteralSyntax(position, Operations.Negate(position, literal.Value)) : literal;
        }

        private TrackSyntax ReadTrack()
        {
            var name = ReadNewName();
            Expect("=");
            var value = ReadExpression();
            ExpectEndOfLine();
            return new TrackSyntax(name, value);
        }

        private SceneSyntax ReadScene()
        {
            var name = ReadNewName();
            Expect("when");
            var condition = ReadExpression();

            var options = new List<OptionSyntax>();
            var isKept = false;
            if (Current.Kind == TokenKind.NewLine && tokens[index + 1].Is("{")) index++;
            var start = Current;
            // Goes on as if it was there, otherwise every line of the block would be an error
            if (!Accept("{")) problems.Add(new Problem(start.Position, $"Expected '{{', found {start.Description}"));

            while (!SkipNewLines().Is("}"))
            {
                if (Current.Kind == TokenKind.End || Current.Is("var") || Current.Is("track") || Current.Is("scene"))
                {
                    problems.Add(new Problem(start.Position, "This block is never closed, a '}' is missing"));
                    return new SceneSyntax(name, condition, options, isKept);
                }
                Try(() =>
                {
                    if (Accept("keep")) isKept = true;
                    else if (Current.Is("min_duration") || Current.Is("margin")) options.Add(ReadOption());
                    else throw Unexpected("min_duration, margin or keep");
                    ExpectEndOfLine();
                });
            }
            Expect("}");
            ExpectEndOfLine();
            return new SceneSyntax(name, condition, options, isKept);
        }

        private OptionSyntax ReadOption()
        {
            var name = Next();
            Expect("=");
            return new OptionSyntax(name, ReadExpression());
        }

        // From the weakest to the strongest operator
        private ExpressionSyntax ReadExpression() => ReadBinary(ReadAnd, "||");
        private ExpressionSyntax ReadAnd() => ReadBinary(ReadComparison, "&&");

        private ExpressionSyntax ReadComparison()
        {
            var left = ReadFilters();
            if (!IsComparison(Current)) return left;
            var symbol = Next();
            var result = new BinarySyntax(symbol.Position, symbol.Text, left, ReadFilters());
            return IsComparison(Current) ? throw new RuleException(Current.Position, "Comparisons can not follow each other, combine them with &&") : result;
        }

        private static bool IsComparison(Token token) => token.Kind == TokenKind.Symbol && token.Text is "<" or "<=" or ">" or ">=" or "==" or "!=";

        // a + b |> Filter::X(2s) > 3 means ((a + b) |> Filter::X(2s)) > 3
        private ExpressionSyntax ReadFilters()
        {
            var left = ReadSum();
            while (Accept("|>"))
            {
                var name = Current;
                if (name.Kind != TokenKind.Name || !tokens[index + 1].Is("(")) throw Unexpected("a filter such as Filter::MovingAverage(10s)");
                index++;
                left = new FilterSyntax(left, new CallSyntax(name.Position, name.Text, ReadArguments()));
            }
            return left;
        }

        private ExpressionSyntax ReadSum() => ReadBinary(ReadProduct, "+", "-");
        private ExpressionSyntax ReadProduct() => ReadBinary(ReadUnary, "*", "/");

        private ExpressionSyntax ReadBinary(Func<ExpressionSyntax> readOperand, params string[] operators)
        {
            var left = readOperand();
            while (operators.Any(Current.Is))
            {
                var symbol = Next();
                left = new BinarySyntax(symbol.Position, symbol.Text, left, readOperand());
            }
            return left;
        }

        private ExpressionSyntax ReadUnary()
        {
            if (!Current.Is("-") && !Current.Is("!")) return ReadPrimary();
            var symbol = Next();
            return new UnarySyntax(symbol.Position, symbol.Text, ReadUnary());
        }

        private ExpressionSyntax ReadPrimary()
        {
            if (Accept("("))
            {
                var inner = ReadExpression();
                Expect(")");
                return inner;
            }
            if (Current.Kind == TokenKind.Number) return ReadNumber(Next());
            if (Current.Kind != TokenKind.Name) throw Unexpected("a value");

            var name = Next();
            if (name.Text is "true" or "false") return new LiteralSyntax(name.Position, new FixedExpression<bool>(name.Text == "true"));
            return Current.Is("(") ? new CallSyntax(name.Position, name.Text, ReadArguments()) : new NameSyntax(name.Position, name.Text);
        }

        private List<ExpressionSyntax> ReadArguments()
        {
            var arguments = new List<ExpressionSyntax>();
            Expect("(");
            if (Accept(")")) return arguments;
            do arguments.Add(ReadExpression()); while (Accept(","));
            Expect(")");
            return arguments;
        }

        private static LiteralSyntax ReadNumber(Token token)
        {
            var number = string.Concat(token.Text.TakeWhile(x => char.IsAsciiDigit(x) || x == '.'));
            var unit = token.Text[number.Length..];
            var value = double.Parse(number, CultureInfo.InvariantCulture);
            RuleException TooLarge() => new(token.Position, $"'{token.Text}' is too large");

            if (unit == "")
            {
                if (number.Contains('.')) return new LiteralSyntax(token.Position, new FixedExpression<float>(float.Parse(number, CultureInfo.InvariantCulture)));
                return int.TryParse(number, CultureInfo.InvariantCulture, out var integer) ? new LiteralSyntax(token.Position, new FixedExpression<int>(integer)) : throw TooLarge();
            }

            var seconds = value * unit switch
            {
                "ms" => 0.001,
                "s" => 1,
                "min" => 60,
                "h" => 3600,
                _ => throw new RuleException(token.Position, $"Unknown unit '{unit}', use ms, s, min or h"),
            };
            return seconds <= TimeSpan.MaxValue.TotalSeconds / 1000 ? new LiteralSyntax(token.Position, new FixedExpression<TimeSpan>(TimeSpan.FromSeconds(seconds))) : throw TooLarge();
        }
    }
}
