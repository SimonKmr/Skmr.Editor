using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>Checks the names and types of a rule file and creates the expressions that can be evaluated</summary>
    internal class Binder(IReadOnlyList<DataInfo> data, List<Problem> problems)
    {
        // Also those that are only planned, so that files do not have to be changed later
        private static readonly HashSet<string> reservedWords =
        [
            "var", "track", "scene", "when", "keep", "in", "true", "false", "min_duration", "margin", "count",
            "let", "filter", "film", "per", "drop", "show", "at", "for", "if", "else", "join", "pause", "same", "live", "gap", "max_duration", "max_length",
            "score", "order", "time", "start", "end", "duration", "number", "highest", "lowest", "average", "first", "share",
        ];

        private static readonly Dictionary<string, Func<TimeSpan, ITrackFilter>> filters = new()
        {
            ["Filter::MovingAverage"] = window => new MovingAverage(window),
        };

        private readonly Dictionary<string, Expression> names = [];
        private readonly HashSet<string> namesWithProblem = [];

        public List<Variable> Variables { get; } = [];
        public List<SceneRule> Scenes { get; } = [];

        /// <param name="allNames">Also those of statements that could not be read</param>
        public void Bind(IReadOnlyList<StatementSyntax> statements, IEnumerable<string> allNames)
        {
            namesWithProblem.UnionWith(allNames.Except(statements.Select(x => x.Name.Text)));
            foreach (var statement in statements)
            {
                var name = statement.Name.Text;
                try
                {
                    CheckName(statement.Name);
                    if (statement is VariableSyntax variable) names.Add(name, BindVariable(variable));
                    if (statement is TrackSyntax track) names.Add(name, BindTrack(track));
                    if (statement is SceneSyntax scene) Scenes.Add(BindScene(scene));
                }
                catch (RuleException e)
                {
                    problems.Add(e.Problem);
                    namesWithProblem.Add(name);
                }
                catch (UnknownBecauseOfOtherProblemException)
                {
                    namesWithProblem.Add(name);
                }
            }
        }

        private void CheckName(Token name)
        {
            if (reservedWords.Contains(name.Text)) throw new RuleException(name.Position, $"'{name.Text}' is a word of the language");
            if (names.ContainsKey(name.Text) || Scenes.Any(x => x.Name == name.Text)) throw new RuleException(name.Position, $"'{name.Text}' is already defined");
        }

        private Expression BindVariable(VariableSyntax syntax)
        {
            switch (syntax.Type.Text)
            {
                case TypeNames.Integer: return BindVariable<int>(syntax, x => x as Expression<int>);
                case TypeNames.Float: return BindVariable(syntax, Operations.ToFloat);
                case TypeNames.Duration: return BindVariable<TimeSpan>(syntax, x => x as Expression<TimeSpan>);
                case TypeNames.Boolean:
                    if (syntax.Minimum is not null) throw new RuleException(syntax.Minimum.Position, "A bool has no range");
                    var value = GetValue<bool>(syntax.Value, x => x as Expression<bool>, TypeNames.Boolean);
                    Variables.Add(new Variable<bool>(syntax.Name.Text, syntax.Label ?? syntax.Name.Text, value, null, null));
                    return new FixedExpression<bool>(value);
                default:
                    string[] types = [TypeNames.Integer, TypeNames.Float, TypeNames.Boolean, TypeNames.Duration];
                    throw new RuleException(syntax.Type.Position, $"Unknown type '{syntax.Type.Text}', use {string.Join(", ", types[..^1])} or {types[^1]}");
            }
        }

        private FixedExpression<T> BindVariable<T>(VariableSyntax syntax, Func<Expression, Expression<T>?> convert) where T : struct, IComparable<T>
        {
            if (syntax.Minimum is null || syntax.Maximum is null) throw new RuleException(syntax.Name.Position, $"'{syntax.Name.Text}' needs a range, for example 3 in 1..10");

            var type = syntax.Type.Text;
            var value = GetValue(syntax.Value, convert, type);
            var minimum = GetValue(syntax.Minimum, convert, type);
            var maximum = GetValue(syntax.Maximum, convert, type);
            if (minimum.CompareTo(maximum) >= 0) throw new RuleException(syntax.Maximum.Position, "The end of the range has to be larger than its start");
            if (value.CompareTo(minimum) < 0 || value.CompareTo(maximum) > 0) throw new RuleException(syntax.Value.Position, "The value is outside of its range");

            Variables.Add(new Variable<T>(syntax.Name.Text, syntax.Label ?? syntax.Name.Text, value, minimum, maximum));
            return new FixedExpression<T>(value);
        }

        private static T GetValue<T>(LiteralSyntax syntax, Func<Expression, Expression<T>?> convert, string type) where T : struct
        {
            return convert(syntax.Value) is FixedExpression<T> { Value: { } value } ? value : throw WrongType(syntax.Position, type, syntax.Value);
        }

        private static RuleException WrongType(Position position, string expected, Expression found)
        {
            var hint = expected == TypeNames.Duration ? " such as 2s" : "";
            return new RuleException(position, $"{expected}{hint} is needed here, but this is {found.TypeName}");
        }

        private Expression BindTrack(TrackSyntax syntax)
        {
            var value = Bind(syntax.Value);
            if (value.IsFixed) throw new RuleException(syntax.Value.Position, "This is the same for every picture and not a track");
            return value switch
            {
                Expression<int> x => new TrackExpression<int>(x),
                Expression<float> x => new TrackExpression<float>(x),
                Expression<bool> x => new TrackExpression<bool>(x),
                Expression<TimeSpan> x => new TrackExpression<TimeSpan>(x),
                _ => throw new NotSupportedException(value.TypeName),
            };
        }

        private SceneRule BindScene(SceneSyntax syntax)
        {
            var condition = Bind(syntax.Condition);
            if (condition is not Expression<bool> isMatch) throw WrongType(syntax.Condition.Position, TypeNames.Boolean, condition);

            var options = new Dictionary<string, TimeSpan>();
            foreach (var option in syntax.Options)
            {
                var value = GetFixedDuration(option.Value);
                if (option.Name.Is("min_duration") && value < TimeSpan.Zero) throw new RuleException(option.Value.Position, "min_duration can not be negative");
                if (!options.TryAdd(option.Name.Text, value)) throw new RuleException(option.Name.Position, $"'{option.Name.Text}' is there twice");
            }
            return new SceneRule(syntax.Name.Text, isMatch, options.GetValueOrDefault("min_duration"), options.GetValueOrDefault("margin"), syntax.IsKept);
        }

        private TimeSpan GetFixedDuration(ExpressionSyntax syntax)
        {
            var value = Bind(syntax);
            if (value is not Expression<TimeSpan> duration) throw WrongType(syntax.Position, TypeNames.Duration, value);
            if (duration is not FixedExpression<TimeSpan> x) throw new RuleException(syntax.Position, "A fixed value is needed here, but this has one for every picture");
            return x.Value ?? throw new RuleException(syntax.Position, "This can not be calculated");
        }

        private Expression Bind(ExpressionSyntax syntax) => syntax switch
        {
            LiteralSyntax x => x.Value,
            NameSyntax x => BindName(x),
            CallSyntax x => BindCall(x),
            FilterSyntax x => BindFilter(x),
            UnarySyntax { Operator: "!" } x => Operations.Not(x.Position, Bind(x.Operand)),
            UnarySyntax x => Operations.Negate(x.Position, Bind(x.Operand)),
            BinarySyntax x => Operations.Combine(x.Position, x.Operator, Bind(x.Left), Bind(x.Right)),
            _ => throw new NotSupportedException(syntax.GetType().Name),
        };

        private Expression BindName(NameSyntax syntax)
        {
            if (names.TryGetValue(syntax.Name, out var known)) return known;
            if (namesWithProblem.Contains(syntax.Name)) throw new UnknownBecauseOfOtherProblemException();

            if (data.FirstOrDefault(x => GetName(x) == syntax.Name) is not { } info)
            {
                throw new RuleException(syntax.Position, $"Unknown name '{syntax.Name}'{Suggestion.For(syntax.Name, names.Keys.Concat(data.Select(GetName)))}");
            }
            if (info.Kind == DataKind.Feature) throw new RuleException(syntax.Position, $"'{syntax.Name}' is something found in the picture, use count({syntax.Name})");
            return new DataExpression<float>(x => x.Measurements.TryGetValue(info.Name, out var value) ? value : null);
        }

        private static string GetName(DataInfo info) => (info.Kind == DataKind.Feature ? "Feature::" : "Track::") + info.Name;

        private DataExpression<int> BindCall(CallSyntax syntax)
        {
            if (filters.ContainsKey(syntax.Name)) throw new RuleException(syntax.Position, $"'{syntax.Name}' is a filter and stands behind a track and |>");
            if (syntax.Name != "count") throw new RuleException(syntax.Position, $"Unknown function '{syntax.Name}'{Suggestion.For(syntax.Name, ["count"])}");

            var features = data.Where(x => x.Kind == DataKind.Feature).ToArray();
            if (syntax.Arguments is not [NameSyntax name]) throw new RuleException(syntax.Position, "count needs something found in the picture, for example count(Feature::Healthbar)");
            if (features.FirstOrDefault(x => GetName(x) == name.Name) is not { } info)
            {
                throw new RuleException(name.Position, $"Unknown feature '{name.Name}'{Suggestion.For(name.Name, features.Select(GetName))}");
            }
            return new DataExpression<int>(x => x.Features.Count(y => y.Name == info.Name));
        }

        private FilterExpression BindFilter(FilterSyntax syntax)
        {
            var name = syntax.Filter.Name;
            if (!filters.TryGetValue(name, out var create)) throw new RuleException(syntax.Position, $"Unknown filter '{name}'{Suggestion.For(name, filters.Keys)}");

            var input = Bind(syntax.Input);
            if (Operations.ToFloat(input) is not { } track) throw new RuleException(syntax.Input.Position, $"A filter needs numbers, but this is {input.TypeName}");
            if (input.IsFixed) throw new RuleException(syntax.Input.Position, "A filter needs a track, but this is the same for every picture");
            if (syntax.Filter.Arguments is not [var argument]) throw new RuleException(syntax.Position, $"'{name}' needs one Duration, for example {name}(10s)");
            var duration = GetFixedDuration(argument);
            if (duration < TimeSpan.Zero) throw new RuleException(argument.Position, "This can not be negative");
            return new FilterExpression(track, create(duration));
        }

        // The other problem was already reported, a second message would only distract from it
        private class UnknownBecauseOfOtherProblemException : Exception;
    }
}
