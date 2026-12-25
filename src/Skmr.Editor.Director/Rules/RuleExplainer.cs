using Skmr.Editor.Data.Analysis;
using System.Globalization;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>Shows how the rules calculate a value. The tracks of the video are only calculated once.</summary>
    public class RuleExplainer
    {
        private static readonly string[] arithmetic = ["+", "-", "*", "/"];
        private static readonly string[] comparisons = ["<", "<=", ">", ">=", "==", "!="];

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
            return scenes.Select(x => x.Name).Where(x => Uses(statements[x], [])).ToArray();

            bool Uses(StatementSyntax statement, HashSet<string> known)
                => GetTokens(statement).Any(x => GetReferences(x).Any(y => y.Name == name || known.Add(y.Name) && statements.TryGetValue(y.Name, out var next) && Uses(next, known)));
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
                    if (data.FirstOrDefault(x => reference == x.FullName || reference == $"count({x.FullName})") is not { } info) Add(reference, level);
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
                    steps.Add(Create(ExplanationKind.Visible, "visible", scene.VisibleSource, scene.Visible, level + 1, rule.Value));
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

            ExplanationStep Create(ExplanationKind kind, string reference, IReadOnlyList<Token> source, ExpressionSyntax syntax, int level, Expression? sceneValue = null)
            {
                var result = values[syntax.Position].GetValue(video, picture);
                var calculation = WriteValues(source, picture, sceneValue);
                // The condition is written with its values, whether it is true is shown by IsSelected
                if (result is null) calculation += calculation == Unknown ? "" : $" = {Unknown}";
                else if (result is not bool && calculation != Format(result)) calculation += $" = {Format(result)}";
                return new(kind, reference, $"{reference} = {Write(source)}", calculation) { Level = level, IsSelected = result as bool?, Value = ToNumber(result) };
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
                var end = i;
                while (!source[end].Is(")")) end++;
                yield return (string.Concat(source.Skip(i).Take(end - i + 1).Select(x => x.Text)), token, source[end], value);
                i = end;
            }
        }

        private static string Write(IReadOnlyList<Token> source) => Join(source.Select(x => (x.Text, x, x)));

        private string WriteValues(IReadOnlyList<Token> source, int picture, Expression? sceneValue)
        {
            var parts = Split(source).ToArray();
            var result = parts.Select((_, i) => Write(i, Format)).ToArray();

            for (int i = 1; i + 1 < parts.Length; i++)
            {
                // Otherwise 5.999 < 6 would look like 6 < 6
                if (parts[i].First.Kind != TokenKind.Symbol || !comparisons.Contains(parts[i].Name) || result[i - 1] != result[i + 1]) continue;
                (result[i - 1], result[i + 1]) = (Write(i - 1, FormatExact), Write(i + 1, FormatExact));
            }
            return Join(parts.Select((x, i) => (result[i], x.First, x.Last)));

            bool IsArithmetic(int index) => index >= 0 && index < parts.Length && parts[index].First.Kind == TokenKind.Symbol && arithmetic.Contains(parts[index].Name);

            string Write(int index, Func<object?, string> format)
            {
                var part = parts[index];
                var expression = part.Name == Binder.SceneValue ? sceneValue : part.Value;
                if (expression is null) return part.Name;
                var value = expression.GetValue(video, picture);
                // As it is set, like the numbers in the rules
                if (expression.IsFixed) format = FormatExact;
                // true * 6 would be hard to understand
                return format(value is bool condition && (IsArithmetic(index - 1) || IsArithmetic(index + 1)) ? condition ? 1 : 0 : value);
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

        private static string Format(object? value) => value is float x ? x.ToString(Math.Abs(x) switch
        {
            0 => "0",
            < 0.0001f => "0.0e0",
            < 0.01f => "0.#####",
            _ => "0.##",
        }, CultureInfo.InvariantCulture) : FormatExact(value);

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
