using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules.Filters;
using System.Globalization;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>Shows how the rules calculate a value. The tracks of the video are only calculated once.</summary>
    public class RuleExplainer
    {
        private static readonly string[] arithmetic = ["+", "-", "*", "/"];

        private readonly IReadOnlyDictionary<string, StatementSyntax> statements;
        private readonly IReadOnlyDictionary<Position, Expression> values;
        private readonly IReadOnlyList<Variable> variables;
        private readonly IReadOnlyList<SceneRule> scenes;
        private readonly IReadOnlyList<DataInfo> data;
        private readonly VideoTracks video;

        internal RuleExplainer(IReadOnlyList<StatementSyntax> statements, IReadOnlyDictionary<Position, Expression> values, IReadOnlyList<Variable> variables,
            IReadOnlyList<SceneRule> scenes, IReadOnlyList<DataInfo> data, VideoTracks video)
        {
            this.statements = statements.ToDictionary(x => x.Name.Text);
            (this.values, this.variables, this.scenes, this.data, this.video) = (values, variables, scenes, data, video);
        }

        public bool IsScene(string name) => scenes.Any(x => x.Name == name);

        /// <param name="name">As written in the rules, such as Track::Motion or count(Feature::Healthbar)</param>
        /// <returns>The names of all scenes that need this track or data, in the order of the rules</returns>
        public IReadOnlyList<string> FindScenes(string name)
        {
            // The case of notes does not matter
            var comparison = DataInfo.FindNote(name) is null ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return scenes.Select(x => x.Name).Where(x => Uses(statements[x], [])).ToArray();

            bool Uses(StatementSyntax statement, HashSet<string> known)
                => GetTokens(statement).Any(x => GetReferences(x).Any(y => string.Equals(y.Name, name, comparison) || known.Add(y.Name) && statements.TryGetValue(y.Name, out var next) && Uses(next, known)));
        }

        /// <param name="name">Of a scene or track in the rules</param>
        /// <param name="picture">Index of the analyzed picture</param>
        /// <returns>null if the rules do not contain it</returns>
        public Explanation? Explain(string name, int picture)
        {
            if (picture < 0 || picture >= video.Pictures.Count || statements.GetValueOrDefault(name) is not (SceneSyntax or TrackSyntax)) return null;

            var steps = new List<ExplanationStep>();
            // They belong to several steps and are therefore at the end
            var sources = new List<ExplanationStep>();
            var known = new HashSet<string>();
            Add(name, 0);
            return new Explanation(name, picture, [.. steps, .. sources.Where(x => x.Kind == ExplanationKind.Data), .. sources.Where(x => x.Kind == ExplanationKind.Variable)]);

            void Add(string reference, int level)
            {
                if (!known.Add(reference)) return;
                switch (statements.GetValueOrDefault(reference))
                {
                    case SceneSyntax scene: AddScene(scene, level); break;
                    case TrackSyntax track: AddTrack(track, level); break;
                    case VariableSyntax: AddVariable(variables.First(x => x.Name == reference)); break;
                }
            }

            void AddReferences(IReadOnlyList<Token> source, int level)
            {
                foreach (var (reference, value) in GetReferences(source))
                {
                    if ((data.FirstOrDefault(x => reference == x.FullName || reference == $"count({x.FullName})") ?? DataInfo.FindNote(reference) ?? DataInfo.FindSound(reference, data)) is not { } info) Add(reference, level);
                    else if (known.Add(reference)) sources.Add(new(ExplanationKind.Data, reference, reference, Format(value.GetValue(video, picture))) { Data = info, Value = ToNumber(value.GetValue(video, picture)) });
                }
            }

            void AddScene(SceneSyntax scene, int level)
            {
                var rule = scenes.First(x => x.Name == scene.Name.Text);
                var isVisible = rule.Visible.GetValue(video, picture) is true;
                steps.Add(Create(ExplanationKind.Scene, reference: scene.Name.Text, scene.Source, scene.Value, level) with { IsSelected = isVisible, Value = ToNumber(rule.Value.GetValue(video, picture)) });
                if (scene.Visible is not null)
                {
                    steps.Add(Create(ExplanationKind.Visible, "visible", scene.VisibleSource, scene.Visible, level + 1));
                }
                AddReferences(scene.Source, level + 1);
                AddReferences(scene.VisibleSource, level + 1);
            }

            void AddTrack(TrackSyntax track, int level)
            {
                steps.Add(Create(ExplanationKind.Track, track.Name.Text, track.Source, track.Value, level));
                foreach (var filter in track.Filters)
                {
                    var expression = (FilterExpression)values[filter.Position];
                    var (before, after) = ((float?)expression.Input.GetValue(video, picture), (float?)expression.GetValue(video, picture));
                    var (old, current) = FormatDifferent(before, after);
                    // 0.4996 is below 0.5
                    if (expression.Filter is AtLeast { Limit: var limit } && before != limit && Format(before) == Format(limit)) (old, current) = (FormatExact(before), FormatExact(after));
                    steps.Add(new(ExplanationKind.Filter, filter.Name, Write(filter.Source), before == after ? $"stays {current}" : $"{old} → {current}")
                    {
                        Level = level + 1,
                        IsUnchanged = before == after,
                        IsSelected = before == after || !Selection.IsSelected(before) && !Selection.IsSelected(after) ? null : Selection.IsSelected(after),
                        Note = expression.Filter.Explain(video.Pictures, video.GetOrAdd(expression.Input, () => expression.Input.Evaluate(video)), picture),
                        Value = after,
                    });
                }
                AddReferences(track.Source, level + 1);
                foreach (var filter in track.Filters) AddReferences(filter.Source, level + 1);
            }

            void AddVariable(Variable variable)
            {
                var value = variable switch
                {
                    Variable<int> x => FormatExact(x.Value),
                    Variable<float> x => FormatExact(x.Value),
                    Variable<bool> x => FormatExact(x.Value),
                    Variable<TimeSpan> x => FormatExact(x.Value),
                    _ => throw new NotSupportedException(variable.GetType().Name),
                };
                sources.Add(new(ExplanationKind.Variable, variable.Name, variable.Name, value) { Note = variable.Label == variable.Name ? null : variable.Label });
            }

            ExplanationStep Create(ExplanationKind kind, string reference, IReadOnlyList<Token> source, ExpressionSyntax syntax, int level)
            {
                var result = values[syntax.Position].GetValue(video, picture);
                var calculation = WriteValues(source, syntax, picture);
                // The condition is written with its values, whether it is true is shown by IsSelected
                if (result is null) calculation += calculation == Unknown ? "" : $" = {Unknown}";
                else if (result is not bool && calculation != Format(result)) calculation += $" = {Format(result)}";
                return new(kind, reference, $"{reference} = {Write(source)}", calculation) { Level = level, IsSelected = result as bool?, IsCondition = result is bool, Value = ToNumber(result) };
            }
        }

        private static IEnumerable<IReadOnlyList<Token>> GetTokens(StatementSyntax statement) => statement switch
        {
            SceneSyntax x => [x.Source, x.VisibleSource],
            TrackSyntax x => [x.Source, .. x.Filters.Select(y => y.Source)],
            _ => [],
        };

        // Of filters only the arguments
        private IEnumerable<(string Name, Expression Value)> GetReferences(IReadOnlyList<Token> source)
        {
            foreach (var part in Split(source))
            {
                if (part.Value is { } value and not FilterExpression && part.Name != Binder.SceneValue) yield return (part.Name, value);
            }
        }

        // A function belongs together with its argument, everything else is a part of its own
        private IEnumerable<(string Name, Token First, Token Last, Expression? Value)> Split(IReadOnlyList<Token> source)
        {
            for (int i = 0; i < source.Count; i++)
            {
                var token = source[i];
                var value = token.Kind == TokenKind.Name && token.Text is not ("true" or "false") ? values.GetValueOrDefault(token.Position) : null;
                if (value is null or FilterExpression || i + 1 >= source.Count || !source[i + 1].Is("("))
                {
                    yield return (token.Text, token, token, value);
                    continue;
                }
                var end = i + 1;
                for (int depth = 1; depth > 0; depth += source[end].Is("(") ? 1 : source[end].Is(")") ? -1 : 0) end++;
                // Without additional parentheses, so that it is always the same name
                yield return ($"{token.Text}({string.Concat(source.Skip(i + 1).Take(end - i).Where(x => !x.Is("(") && !x.Is(")")).Select(x => x.Text))})", token, source[end], value);
                i = end;
            }
        }

        private static string Write(IReadOnlyList<Token> source) => Join(source.Select(x => (x.Text, x, x)));

        /// <summary>Whether the calculation is still right with the values as they are written, otherwise 5.999 &lt; 6 would become 6 &lt; 6.</summary>
        private bool CanRound(ExpressionSyntax syntax, int picture)
        {
            return Round(syntax) is not null;

            // null if a result would be different
            Expression? Round(ExpressionSyntax part)
            {
                var exact = values[part.Position];
                if (part is not (UnarySyntax or BinarySyntax))
                {
                    return exact switch
                    {
                        Expression<float> x => new FixedExpression<float>((float?)x.GetValue(video, picture) is { } value ? x.IsFixed ? value : float.Parse(Texts.Write(value), CultureInfo.InvariantCulture) : null),
                        Expression<int> x => new FixedExpression<int>((int?)x.GetValue(video, picture)),
                        Expression<bool> x => new FixedExpression<bool>((bool?)x.GetValue(video, picture)),
                        Expression<TimeSpan> x => new FixedExpression<TimeSpan>((TimeSpan?)x.GetValue(video, picture)),
                        _ => throw new NotSupportedException(exact.TypeName),
                    };
                }

                Expression? result = null;
                if (part is UnarySyntax unary && Round(unary.Operand) is { } operand)
                {
                    result = unary.Operator == "!" ? Operations.Not(part.Position, operand) : Operations.Negate(part.Position, operand);
                }
                if (part is BinarySyntax binary && Round(binary.Left) is { } left && Round(binary.Right) is { } right) result = Operations.Combine(part.Position, binary.Operator, left, right);
                return result is not null && IsSimilar(result.GetValue(video, picture), exact.GetValue(video, picture)) ? result : null;
            }

            static bool IsSimilar(object? rounded, object? exact) => (rounded, exact) switch
            {
                (float x, float y) => Math.Sign(x) == Math.Sign(y) && Math.Abs(x - y) <= Math.Abs(y) * 0.05f,
                (null, null) => true,
                _ => Equals(rounded, exact),
            };
        }

        private string WriteValues(IReadOnlyList<Token> source, ExpressionSyntax syntax, int picture)
        {
            var parts = Split(source).ToArray();
            Func<object?, string> format = CanRound(syntax, picture) ? Format : FormatExact;
            return Join(parts.Select((x, i) => (Write(i), x.First, x.Last)));

            bool Is(int index, params string[] symbols) => index >= 0 && index < parts.Length && parts[index].First.Kind == TokenKind.Symbol && symbols.Contains(parts[index].Name);

            // Also as (!moving) * 5
            bool IsNumber(int index)
            {
                var (before, after) = (index - 1, index + 1);
                while (Is(before, "!") || Is(before, "(") && Is(after, ")"))
                {
                    if (Is(before, "(")) after++;
                    before--;
                }
                return Is(before, arithmetic) || Is(after, arithmetic);
            }

            string Write(int index)
            {
                var part = parts[index];
                if (part.Value is not { } expression) return part.Name;
                var value = expression.GetValue(video, picture);
                // true * 6 would be hard to understand
                if (value is bool condition && IsNumber(index)) return condition ? "1" : "0";
                // As it is set, like the numbers in the rules
                return expression.IsFixed ? FormatExact(value) : format(value);
            }
        }

        // With the spaces of the file, but in one line
        private static string Join(IEnumerable<(string Text, Token First, Token Last)> parts)
        {
            var result = "";
            Token? last = null;
            foreach (var part in parts)
            {
                if (last is not null && part.First.Start > last.End) result += " ";
                result += part.Text;
                last = part.Last;
            }
            return result;
        }

        #region Values

        private const string Unknown = "unknown";

        private static float? ToNumber(object? value) => value switch
        {
            float x => x,
            int x => x,
            bool x => x ? 1 : 0,
            _ => null,
        };

        private static string Format(object? value) => value is float x ? Texts.Write(x) : FormatExact(value);

        private static string FormatExact(object? value) => value switch
        {
            null => Unknown,
            bool x => x ? "true" : "false",
            TimeSpan x => string.Create(CultureInfo.InvariantCulture, $"{x.TotalSeconds:0.###}s"),
            IFormattable x => x.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };

        private static (string, string) FormatDifferent(float? first, float? second)
        {
            var (a, b) = (Format(first), Format(second));
            return a == b && first != second ? (FormatExact(first), FormatExact(second)) : (a, b);
        }

        #endregion
    }
}
