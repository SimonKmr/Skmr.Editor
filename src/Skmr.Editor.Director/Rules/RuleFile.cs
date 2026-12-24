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
        private readonly IReadOnlyList<VariableSyntax> variables;
        private readonly IReadOnlyList<SceneRule> scenes;

        public string Text { get; }

        /// <summary>In the order of the text. With a problem nothing can be evaluated.</summary>
        public IReadOnlyList<Problem> Problems { get; }

        /// <summary>What can be changed in a UI, in the order of the text</summary>
        public IReadOnlyList<Variable> Variables { get; }

        private RuleFile(string text, IReadOnlyList<DataInfo> data)
        {
            Text = text;
            this.data = data;

            var problems = new List<Problem>();
            var parser = new Parser(new Lexer(text, problems).Read(), problems);
            var statements = parser.ReadFile();
            var binder = new Binder(data, problems);
            binder.Bind(statements, parser.DefinedNames);

            variables = statements.OfType<VariableSyntax>().ToArray();
            scenes = binder.Scenes;
            Variables = binder.Variables;
            Problems = problems.OrderBy(x => x.Position).ToArray();
        }

        /// <param name="data">What the analyzer supplies, everything else is an unknown name</param>
        public static RuleFile Parse(string text, IReadOnlyList<DataInfo> data) => new(text, data);

        /// <summary>Replaces the value of a variable in the text, everything else stays as it is.</summary>
        /// <param name="value">As written in a rule file, such as 2.5s</param>
        public RuleFile Change(string variable, string value)
        {
            var syntax = variables.FirstOrDefault(x => x.Name.Text == variable) ?? throw new ArgumentException($"There is no variable '{variable}'", nameof(variable));
            return new RuleFile(Text[..syntax.ValueStart] + value + Text[syntax.ValueEnd..], data);
        }

        public DirectorResult Direct(VideoAnalysis analysis)
        {
            if (Problems.Count > 0) throw new InvalidOperationException($"The rules contain problems: {Problems[0]}");

            var video = new VideoTracks(analysis);
            var found = scenes.SelectMany(x => x.Find(video)).ToArray();
            var clips = TimeRange.Merge(found.Where(x => x.IsKept).Select(x => x.Range).OrderBy(x => x.Start));
            return new DirectorResult(found, clips);
        }
    }
}
