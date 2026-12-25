using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>
    /// Describes which parts of a video are interesting, the language is explained in RULES.md. The text is never
    /// changed, a moved slider results in a new file.
    /// </summary>
    public class RuleFile
    {
        private readonly IReadOnlyList<DataInfo> data;
        private readonly IReadOnlyList<StatementSyntax> statements;
        private readonly IReadOnlyDictionary<Position, Expression> values;
        private readonly IReadOnlyList<VariableSyntax> variables;
        private readonly IReadOnlyList<SceneRule> scenes;
        private readonly FilmRule film;
        private readonly IReadOnlyList<(string Name, Expression<float> Value)> tracks;

        public string Text { get; }

        /// <summary>In the order of the text. With a problem nothing can be evaluated.</summary>
        public IReadOnlyList<Problem> Problems { get; }

        /// <summary>Names of notes that no video has. They have no effect, but the rules can be evaluated.</summary>
        public IReadOnlyList<Problem> Warnings { get; }

        /// <summary>What can be changed in a UI, in the order of the text</summary>
        public IReadOnlyList<Variable> Variables { get; }

        /// <summary>All statements in the order of the text, also with problems as long as they have a name</summary>
        public IReadOnlyList<Definition> Definitions { get; }

        public IReadOnlyList<Limit> Limits { get; }

        /// <summary>The language needs the word itself</summary>
        public static bool IsReserved(string name) => Binder.IsReserved(name);

        /// <summary>All that exist</summary>
        public static IReadOnlyList<Filter> Filters => Binder.Filters;

        private RuleFile(string text, IReadOnlyList<DataInfo> data)
        {
            Text = text;
            this.data = data;

            var problems = new List<Problem>();
            var tokens = new Lexer(text, problems).Read();
            var parser = new Parser(tokens, problems);
            statements = parser.ReadFile();
            var binder = new Binder(data, problems);
            binder.Bind(statements, parser.DefinedNames);

            variables = statements.OfType<VariableSyntax>().ToArray();
            values = binder.Values;
            scenes = binder.Scenes;
            film = binder.Film ?? new FilmRule(null);
            Variables = binder.Variables;
            tracks = binder.Tracks;
            Limits = binder.Limits;
            Definitions = parser.Definitions;
            Problems = Complete(problems);
            Warnings = Complete(binder.Warnings);

            Problem[] Complete(IEnumerable<Problem> found) => found.OrderBy(x => x.Position).Select(x => x with { Length = GetLength(tokens, x.Position) }).ToArray();
        }

        private static int GetLength(IReadOnlyList<Token> tokens, Position position)
            => tokens.FirstOrDefault(x => x.Position == position && x.Kind is not (TokenKind.NewLine or TokenKind.End)) is { } token ? token.End - token.Start : 1;

        /// <param name="data">What the analyzer supplies and what the user wrote down</param>
        public static RuleFile Parse(string text, IReadOnlyList<DataInfo> data) => new(text, data);

        /// <summary>Replaces the value of a variable in the text, everything else stays as it is.</summary>
        /// <param name="value">As written in a rule file, such as 2.5s</param>
        public RuleFile Change(string variable, string value)
        {
            var syntax = variables.FirstOrDefault(x => x.Name.Text == variable) ?? throw new ArgumentException($"There is no variable '{variable}'", nameof(variable));
            return new RuleFile(Text[..syntax.ValueStart] + value + Text[syntax.ValueEnd..], data);
        }

        /// <summary>Also works with problems.</summary>
        /// <param name="line">Index of the line</param>
        /// <param name="column">Index in the line, where something is written</param>
        /// <returns>What can be written there</returns>
        public Completions Complete(int line, int column) => new Completer(data, Definitions, Variables).Find(Text, line, column);

        /// <summary>For showing how a value was calculated</summary>
        public RuleExplainer CreateExplainer(VideoAnalysis analysis)
        {
            if (Problems.Count > 0) throw new InvalidOperationException($"The rules contain problems: {Problems[0]}");
            return new RuleExplainer(statements, values, Variables, scenes, data, new VideoTracks(analysis));
        }

        public DirectorResult Direct(VideoAnalysis analysis)
        {
            if (Problems.Count > 0) throw new InvalidOperationException($"The rules contain problems: {Problems[0]}");

            var video = new VideoTracks(analysis);
            var result = film.Choose(scenes.SelectMany(x => x.Find(video)).ToArray());
            return result with { Tracks = tracks.Select(x => new TrackValues(x.Name, x.Value.Evaluate(video))).ToArray() };
        }
    }
}
