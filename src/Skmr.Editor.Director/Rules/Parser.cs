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

        /// <summary>Like <see cref="DefinedNames"/>, but also the film</summary>
        public List<Definition> Definitions { get; } = [];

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
            while (SkipNewLines().Kind != TokenKind.End)
            {
                var first = Current;
                int names = DefinedNames.Count;
                Try(() => statements.Add(ReadStatement()));
                AddDefinition(first, DefinedNames.Skip(names).FirstOrDefault());
            }
            return statements;
        }

        private void AddDefinition(Token first, string? name)
        {
            DefinitionKind? kind = first.Text switch
            {
                "var" => DefinitionKind.Variable,
                "track" => DefinitionKind.Track,
                "scene" => DefinitionKind.Scene,
                "film" => DefinitionKind.Film,
                _ => null,
            };
            if (kind == DefinitionKind.Film) name = first.Text;
            if (first.Kind != TokenKind.Name || kind is null || name is null) return;
            int last = index - 1;
            while (tokens[last].Kind == TokenKind.NewLine) last--;
            Definitions.Add(new Definition(kind.Value, name, first.Position.Line, tokens[last].Position.Line));
        }

        private StatementSyntax ReadStatement()
        {
            if (Accept("var")) return ReadVariable();
            if (Accept("track")) return ReadTrack();
            if (Accept("scene")) return ReadScene();
            if (Current.Is("film")) return ReadFilm();
            throw Unexpected("var, track, scene or film");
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
            var name = ReadNewName();
            Expect(":");
            if (Current.Kind != TokenKind.Name) throw Unexpected("a type");
            var type = Next();
            Expect("=");

            int start = Current.Start;
            var value = ReadLiteral();
            int end = tokens[index - 1].End;

            string? label = null;
            LiteralSyntax? minimum = null, maximum = null;
            ReadBlock(option =>
            {
                switch (option.Text)
                {
                    case "label":
                        if (Current.Kind != TokenKind.Text) throw Unexpected("a text in \"\"");
                        label = Next().Text;
                        break;
                    case "range":
                        minimum = ReadLiteral();
                        Expect("..");
                        maximum = ReadLiteral();
                        break;
                }
            }, "label", "range");
            return new VariableSyntax(name, label, type, value, minimum, maximum, start, end);
        }

        private LiteralSyntax ReadLiteral()
        {
            var position = Current.Position;
            var isNegative = Accept("-");
            if (ReadPrimary() is not LiteralSyntax literal) throw new RuleException(position, "A fixed value such as 3, 0.5, 2s or true is needed here");
            return isNegative ? new LiteralSyntax(position, Operations.Negate(position, literal.Value)) : literal;
        }

        private Token[] GetSource(int start) => tokens.Skip(start).Take(index - start).Where(x => x.Kind != TokenKind.NewLine).ToArray();

        private TrackSyntax ReadTrack()
        {
            var name = ReadNewName();
            Expect("=");
            int start = index;
            var value = ReadExpression();
            var source = GetSource(start);

            var filters = new List<CallSyntax>();
            while (Accept("|>"))
            {
                var filter = Current;
                if (filter.Kind != TokenKind.Name || !tokens[index + 1].Is("(")) throw Unexpected("a filter such as Filter::MovingAverage(10s)");
                int filterStart = index++;
                filters.Add(new CallSyntax(filter.Position, filter.Text, ReadArguments()) { Source = GetSource(filterStart) });
            }
            ExpectEndOfLine();
            return new TrackSyntax(name, value, filters) { Source = source };
        }

        private SceneSyntax ReadScene()
        {
            var name = ReadNewName();
            Expect("=");
            int start = index;
            var value = ReadExpression();
            var source = GetSource(start);
            CheckNoFilter();

            ExpressionSyntax? visible = null;
            Token[] visibleSource = [];
            ReadBlock(_ =>
            {
                int visibleStart = index;
                visible = ReadExpression();
                visibleSource = GetSource(visibleStart);
                CheckNoFilter();
            }, "visible");
            return new SceneSyntax(name, value, visible) { Source = source, VisibleSource = visibleSource };
        }

        private FilmSyntax ReadFilm()
        {
            var name = Next();
            if (!Current.Is("{") && !(Current.Kind == TokenKind.NewLine && tokens[index + 1].Is("{"))) throw Unexpected("'{'");

            ExpressionSyntax? maxLength = null;
            ReadBlock(_ => maxLength = ReadExpression(), "max_length");
            return new FilmSyntax(name, maxLength);
        }

        /// <summary>Reads the options in { }, the whole block can be left out</summary>
        /// <param name="readValue">Called for every option after its =</param>
        private void ReadBlock(Action<Token> readValue, params string[] options)
        {
            if (Current.Kind == TokenKind.NewLine && tokens[index + 1].Is("{")) index++;
            if (Accept("{"))
            {
                var known = new HashSet<string>();
                while (!SkipNewLines().Is("}"))
                {
                    if (!options.Any(Current.Is)) throw Unexpected($"{string.Join(", ", options)} or '}}'");
                    var option = Next();
                    if (!known.Add(option.Text)) throw new RuleException(option.Position, $"'{option.Text}' is there twice");
                    Expect("=");
                    readValue(option);
                    ExpectEndOfLine();
                }
                Expect("}");
            }
            ExpectEndOfLine();
        }

        private void CheckNoFilter()
        {
            if (Current.Is("|>")) throw new RuleException(Current.Position, "Filters belong to a track, a scene only combines tracks");
        }

        // From the weakest to the strongest operator
        private ExpressionSyntax ReadExpression() => ReadBinary(ReadAnd, "||");
        private ExpressionSyntax ReadAnd() => ReadBinary(ReadComparison, "&&");

        private ExpressionSyntax ReadComparison()
        {
            var left = ReadSum();
            if (!IsComparison(Current)) return left;
            var symbol = Next();
            var result = new BinarySyntax(symbol.Position, symbol.Text, left, ReadSum());
            return IsComparison(Current) ? throw new RuleException(Current.Position, "Comparisons can not follow each other, combine them with &&") : result;
        }

        private static bool IsComparison(Token token) => token.Kind == TokenKind.Symbol && token.Text is "<" or "<=" or ">" or ">=" or "==" or "!=";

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
            return seconds <= TimeSpan.MaxValue.TotalSeconds / 1000 ? new LiteralSyntax(token.Position, new FixedExpression<TimeSpan>(TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond)))) : throw TooLarge();
        }
    }
}
