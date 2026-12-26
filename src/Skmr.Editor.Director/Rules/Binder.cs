using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules.Filters;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>Checks the names and types of a rule file and creates the expressions that can be evaluated</summary>
    internal class Binder(IReadOnlyList<DataInfo> data, List<Problem> problems)
    {
        // Also those that are only planned, so that files do not have to be changed later
        private static readonly HashSet<string> reservedWords =
        [
            "var", "track", "scene", "label", "range", "true", "false", "count", "visible", "max_length",
            "let", "filter", "film", "per", "mark", "drop", "show", "at", "for", "if", "else", "live",
            "order", "time", "start", "end", "duration", "number", "highest", "lowest", "average", "first", "share",
        ];

        private static readonly Dictionary<string, FilterInfo> filters = new()
        {
            ["Filter::MovingAverage"] = new("10s", "Average around every moment", x => x is FixedExpression<TimeSpan> { Value: { } window } ? new MovingAverage(window) : null),
            ["Filter::AtLeast"] = new("0.5", "Lower values become 0", x => Operations.ToFloat(x) is FixedExpression<float> { Value: { } limit } ? new AtLeast(limit) : null),
            ["Filter::MinDuration"] = new("3s", "Parts that are shorter become 0", x => x is FixedExpression<TimeSpan> { Value: { } minimum } ? new MinDuration(minimum) : null),
            ["Filter::Margin"] = new("1s", "Parts above 0 become longer on both sides", x => x is FixedExpression<TimeSpan> { Value: { } length } ? new Margin(length) : null),
        };

        /// <param name="Example">An argument for error messages</param>
        /// <param name="Create">Returns null if the argument has the wrong type</param>
        private record FilterInfo(string Example, string Description, Func<Expression, ITrackFilter?> Create);

        /// <summary>Everything that can stand behind |>, in alphabetical order</summary>
        public static IReadOnlyList<Filter> Filters { get; } = filters.Select(x => new Filter(x.Key, x.Value.Example, x.Value.Description)).OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();

        private readonly Dictionary<string, Expression> names = [];
        private readonly HashSet<string> namesWithProblem = [];

        // Only known in the block of a scene
        public const string SceneValue = "Scene::Value";
        private Expression? sceneValue;

        /// <summary>What stands at a position: names, functions, operators and filters</summary>
        public Dictionary<Position, Expression> Values { get; } = [];

        public List<Variable> Variables { get; } = [];
        public List<SceneRule> Scenes { get; } = [];

        /// <summary>All with a number or a condition, their names and values</summary>
        public List<(string Name, Expression<float> Value)> Tracks { get; } = [];
        public List<Limit> Limits { get; } = [];

        /// <summary>The rules can still be used</summary>
        public List<Problem> Warnings { get; } = [];

        public static bool IsReserved(string name) => reservedWords.Contains(name);

        /// <summary>null if the file does not contain one</summary>
        public FilmRule? Film { get; private set; }

        /// <param name="allNames">Also those of statements that could not be read</param>
        public void Bind(IReadOnlyList<StatementSyntax> statements, IEnumerable<string> allNames)
        {
            namesWithProblem.UnionWith(allNames.Except(statements.Select(x => x.Name.Text)));
            foreach (var statement in statements)
            {
                var name = statement.Name.Text;
                try
                {
                    if (statement is FilmSyntax film)
                    {
                        if (Film is not null) throw new RuleException(film.Name.Position, "There can only be one film");
                        Film = BindFilm(film);
                        continue;
                    }

                    CheckName(statement.Name);
                    if (statement is VariableSyntax variable) names.Add(name, BindVariable(variable));
                    if (statement is TrackSyntax track)
                    {
                        var value = BindTrack(track);
                        names.Add(name, value);
                        if (Operations.ToTrack(value) is { } numbers) Tracks.Add((name, numbers));
                        if (FindLimit(track) is { } limit) Limits.Add(limit);
                    }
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
            var type = syntax.Type.Text;
            var value = GetValue(syntax.Value, convert, type);
            T? minimum = null, maximum = null;
            if (syntax.Minimum is not null && syntax.Maximum is not null)
            {
                var (start, end) = (GetValue(syntax.Minimum, convert, type), GetValue(syntax.Maximum, convert, type));
                if (start.CompareTo(end) >= 0) throw new RuleException(syntax.Maximum.Position, "The end of the range has to be larger than its start");
                if (value.CompareTo(start) < 0 || value.CompareTo(end) > 0) throw new RuleException(syntax.Value.Position, "The value is outside of its range");
                (minimum, maximum) = (start, end);
            }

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
            foreach (var filter in syntax.Filters) value = BindFilter(value, filter);
            return value switch
            {
                Expression<int> x => new TrackExpression<int>(x),
                Expression<float> x => new TrackExpression<float>(x),
                Expression<bool> x => new TrackExpression<bool>(x),
                Expression<TimeSpan> x => new TrackExpression<TimeSpan>(x),
                _ => throw new NotSupportedException(value.TypeName),
            };
        }

        // Only the simple cases that can be shown in a curve
        private Limit? FindLimit(TrackSyntax syntax)
        {
            if (syntax.Value is BinarySyntax { Operator: "<" or "<=" or ">" or ">=" } comparison)
            {
                if (GetName(comparison.Left) is { } left && GetVariable(comparison.Right) is var (right, rightValue)) return new Limit(left, right, rightValue);
                if (GetName(comparison.Right) is { } other && GetVariable(comparison.Left) is var (variable, value)) return new Limit(other, variable, value);
            }
            // What was compared is only a part of the curve then
            if (syntax.Filters.LastOrDefault(x => x.Name is "Filter::AtLeast" or "Filter::MovingAverage") is { Name: "Filter::AtLeast", Arguments: [var argument] }
                && GetVariable(argument) is var (name, limit)) return new Limit(syntax.Name.Text, name, limit);
            return null;

            string? GetName(ExpressionSyntax value) => value switch
            {
                NameSyntax x when GetVariable(x) is null => x.Name,
                CallSyntax { Arguments: [NameSyntax feature] } x => $"{x.Name}({feature.Name})",
                _ => null,
            };
            (string Name, float Value)? GetVariable(ExpressionSyntax value)
                => value is NameSyntax x && names.TryGetValue(x.Name, out var known) && Operations.ToFloat(known) is FixedExpression<float> { Value: { } number } ? (x.Name, number) : null;
        }

        private SceneRule BindScene(SceneSyntax syntax)
        {
            var value = Bind(syntax.Value);
            if (Operations.ToTrack(value) is not { } track) throw new RuleException(syntax.Value.Position, $"A scene needs a number or bool, but this is {value.TypeName}");
            track = new TrackExpression<float>(track);
            if (syntax.Visible is null) return new SceneRule(syntax.Name.Text, track, Operations.IsPositive(track));

            sceneValue = track;
            try
            {
                var visible = Bind(syntax.Visible);
                return visible is Expression<bool> condition
                    ? new SceneRule(syntax.Name.Text, track, condition)
                    : throw new RuleException(syntax.Visible.Position, $"visible needs a condition such as {SceneValue} > 0.5, but this is {visible.TypeName}");
            }
            finally
            {
                sceneValue = null;
            }
        }

        private FilmRule BindFilm(FilmSyntax syntax)
        {
            if (syntax.MaxLength is null) return new FilmRule(null);

            var value = Bind(syntax.MaxLength);
            if (value is not FixedExpression<TimeSpan> { Value: { } length }) throw new RuleException(syntax.MaxLength.Position, "max_length needs a fixed Duration such as 8min");
            if (length < TimeSpan.Zero) throw new RuleException(syntax.MaxLength.Position, "This can not be negative");
            return new FilmRule(length);
        }

        private Expression Bind(ExpressionSyntax syntax) => Values[syntax.Position] = syntax switch
        {
            LiteralSyntax x => x.Value,
            NameSyntax x => BindName(x),
            CallSyntax x => BindCall(x),
            UnarySyntax { Operator: "!" } x => Operations.Not(x.Position, Bind(x.Operand)),
            UnarySyntax x => Operations.Negate(x.Position, Bind(x.Operand)),
            BinarySyntax x => Operations.Combine(x.Position, x.Operator, Bind(x.Left), Bind(x.Right)),
            _ => throw new NotSupportedException(syntax.GetType().Name),
        };

        private Expression BindName(NameSyntax syntax)
        {
            if (names.TryGetValue(syntax.Name, out var known)) return known;
            if (syntax.Name == SceneValue) return sceneValue ?? throw new RuleException(syntax.Position, $"{SceneValue} is only known in the block of a scene");
            if (namesWithProblem.Contains(syntax.Name)) throw new UnknownBecauseOfOtherProblemException();

            if (DataInfo.FindNote(syntax.Name) is { } note)
            {
                // It can be deleted, or only exist in another project. The rules must not stop working because of that.
                if (!data.Any(x => string.Equals(x.FullName, syntax.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    Warnings.Add(Suggestion.CreateWarning(syntax.Position, $"No video has '{syntax.Name}', it is always 0", syntax.Name, data.Where(x => x.IsNote).Select(x => x.FullName)));
                }
                return new NoteExpression(note);
            }
            var info = data.FirstOrDefault(x => x.FullName == syntax.Name);
            if (info is null && (info = DataInfo.FindSound(syntax.Name, data)) is not null)
            {
                // The same as for the notes
                Warnings.Add(Suggestion.CreateWarning(syntax.Position, $"No analyzed video has '{syntax.Name}', it has no value", syntax.Name, data.Where(x => x.SoundTrack > 0).Select(x => x.FullName)));
            }
            if (info is null)
            {
                throw Suggestion.CreateProblem(syntax.Position, $"Unknown name '{syntax.Name}'", syntax.Name, names.Keys.Concat(data.Select(x => x.FullName)).Concat(sceneValue is null ? [] : [SceneValue]));
            }
            if (info.Kind == DataKind.Feature) throw new RuleException(syntax.Position, $"'{syntax.Name}' is something found in the picture, use count({syntax.Name})");
            return new DataExpression<float>(x => x.Measurements.TryGetValue(info.Name, out var value) ? value : null);
        }

        private DataExpression<int> BindCall(CallSyntax syntax)
        {
            if (filters.ContainsKey(syntax.Name)) throw new RuleException(syntax.Position, $"'{syntax.Name}' is a filter and stands behind a track and |>");
            if (syntax.Name != "count") throw Suggestion.CreateProblem(syntax.Position, $"Unknown function '{syntax.Name}'", syntax.Name, ["count"]);

            var features = data.Where(x => x.Kind == DataKind.Feature).ToArray();
            if (syntax.Arguments is not [NameSyntax name]) throw new RuleException(syntax.Position, "count needs something found in the picture, for example count(Feature::Healthbar)");
            if (features.FirstOrDefault(x => x.FullName == name.Name) is not { } info)
            {
                throw Suggestion.CreateProblem(name.Position, $"Unknown feature '{name.Name}'", name.Name, features.Select(x => x.FullName));
            }
            return new DataExpression<int>(x => x.Features.Count(y => y.Name == info.Name));
        }

        private FilterExpression BindFilter(Expression input, CallSyntax syntax)
        {
            var name = syntax.Name;
            if (!filters.TryGetValue(name, out var info)) throw Suggestion.CreateProblem(syntax.Position, $"Unknown filter '{name}'", name, filters.Keys);
            if (Operations.ToTrack(input) is not { } track) throw new RuleException(syntax.Position, $"A filter needs numbers, but this track is {input.TypeName}");

            var example = $"for example {name}({info.Example})";
            if (syntax.Arguments is not [var argument]) throw new RuleException(syntax.Position, $"'{name}' needs one value, {example}");
            var value = Bind(argument);
            if (!value.IsFixed) throw new RuleException(argument.Position, $"A fixed value is needed here, {example}");
            if (value is FixedExpression<TimeSpan> { Value.Ticks: < 0 }) throw new RuleException(argument.Position, "This can not be negative");
            var filter = info.Create(value) ?? throw new RuleException(argument.Position, $"'{name}' does not work with this value, {example}");
            var result = new FilterExpression(track, filter);
            Values[syntax.Position] = result;
            return result;
        }

        // The other problem was already reported, a second message would only distract from it
        private class UnknownBecauseOfOtherProblemException : Exception;
    }
}
