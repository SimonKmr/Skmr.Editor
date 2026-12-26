using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>Finds what can be written at a place. The rest of the file can contain errors, especially the line that is still written.</summary>
    internal class Completer(IReadOnlyList<DataInfo> data, IReadOnlyList<Definition> definitions, IReadOnlyList<Variable> variables)
    {
        private static readonly Completion[] statements =
        [
            new("var", "A value that can be changed with a slider"),
            new("track", "One value for every picture"),
            new("scene", "Everything above 0 belongs to it"),
            new("film", "Limits the length of all scenes"),
        ];

        private static readonly Completion[] types =
        [
            new(TypeNames.Float, "A number such as 0.5"),
            new(TypeNames.Integer, "A whole number such as 3"),
            new(TypeNames.Duration, "Such as 500ms, 2s or 1.5min"),
            new(TypeNames.Boolean, "true or false"),
        ];

        /// <param name="line">Index of the line</param>
        /// <param name="column">Index of the character after the caret</param>
        public Completions Find(string text, int line, int column)
        {
            var lines = text.Split('\n');
            var current = lines[line];
            var start = GetNameStart(current, column);
            var end = column;
            while (end < current.Length && (Lexer.IsNamePart(current[end]) || IsSeparator(current, end))) end += IsSeparator(current, end) ? 2 : 1;

            var typed = current[start..column];
            var before = string.Join('\n', lines[..line].Append(current[..start]));
            if (typed.Length > 0 && char.IsAsciiDigit(typed[0]) || IsTextOrComment(current[..start])) return new Completions(start, end, []);

            var items = Find([.. new Lexer(before, []).Read().SkipLast(2)], line + 1).Where(x => IsMatch(x.Text, typed)).ToArray();
            // The argument is already there
            if (end < current.Length && current[end] == '(') items = [.. items.Select(x => x with { Text = x.Text.Split('(')[0], Argument = null })];
            return new Completions(start, end, items);
        }

        // The :: between two parts of a name
        private static bool IsSeparator(string line, int index)
            => index > 0 && index + 2 < line.Length && line[index] == ':' && line[index + 1] == ':' && Lexer.IsNamePart(line[index - 1]) && Lexer.IsNamePart(line[index + 2]);

        private static int GetNameStart(string line, int column)
        {
            var start = column;
            while (start > 0)
            {
                if (Lexer.IsNamePart(line[start - 1])) start--;
                else if (start > 2 && line[start - 1] == ':' && line[start - 2] == ':' && Lexer.IsNamePart(line[start - 3])) start -= 2;
                else break;
            }
            return start;
        }

        private static bool IsTextOrComment(string line)
        {
            var isText = false;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') isText = !isText;
                else if (!isText && line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/') return true;
            }
            return isText;
        }

        // Also finds Filter::Margin for mar, and count(Feature::Healthbar) for health
        private static bool IsMatch(string text, string typed)
        {
            if (typed.Length == 0 || text.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return true;
            var last = text.LastIndexOf("::", StringComparison.Ordinal);
            var inner = text.IndexOf('(');
            return last >= 0 && text.AsSpan(last + 2).StartsWith(typed, StringComparison.OrdinalIgnoreCase)
                || inner >= 0 && text.AsSpan(inner + 1).StartsWith(typed, StringComparison.OrdinalIgnoreCase);
        }

        /// <param name="tokens">Everything before the place</param>
        /// <param name="line">Only names above it are known, starts at 1</param>
        private IEnumerable<Completion> Find(IReadOnlyList<Token> tokens, int line)
        {
            var depth = 0;
            Token? statement = null, first = null, last = null;
            var parentheses = new Stack<Token?>();
            foreach (var token in tokens)
            {
                if (token.Kind == TokenKind.NewLine)
                {
                    if (depth == 0) statement = null;
                    first = last = null;
                    parentheses.Clear();
                    continue;
                }
                statement ??= token;
                if (token.Is("{") || token.Is("}"))
                {
                    depth = Math.Max(0, depth + (token.Is("{") ? 1 : -1));
                    first = last = null;
                    continue;
                }
                if (token.Is("(")) parentheses.Push(last);
                if (token.Is(")")) parentheses.TryPop(out _);
                first ??= token;
                last = token;
            }

            if (last is null) return depth == 0 ? statement is null ? statements : [] : GetOptions(statement!.Text);
            if (last.Is("|>")) return RuleFile.Filters.Select(x => new Completion($"{x.Name}({x.Example})", x.Description, x.Example));
            if (last.Kind != TokenKind.Symbol || last.Is(")")) return [];
            if (first!.Is("var")) return last.Is(":") ? types : [];
            if (first.Text is "label" or "range") return [];

            var known = definitions.Where(x => x.Line < line).ToArray();
            var numbers = known.Where(x => x.Kind == DefinitionKind.Variable)
                .Select(x => new Completion(x.Name, variables.FirstOrDefault(y => y.Name == x.Name)?.Label is { } label && label != x.Name ? label : "Variable"));
            if (parentheses.TryPeek(out var function) && function is { Kind: TokenKind.Name })
            {
                if (function.Is("count")) return data.Where(x => x.Kind == DataKind.Feature).Select(x => new Completion(x.FullName, "Found by the analyzer"));
                // Filters need a fixed value
                return numbers;
            }
            if (first.Is("max_length")) return numbers;
            IEnumerable<Completion> value = first.Is("visible") ? [new(Binder.SceneValue, "The value of this scene")] : [];
            return value.Concat(known.Where(x => x.Kind == DefinitionKind.Track).Select(x => new Completion(x.Name, "Track"))).Concat(numbers)
                .Concat(data.Select(x => x.Kind == DataKind.Feature ? new Completion($"count({x.FullName})", "How many of them are visible") : new Completion(x.FullName, x.IsNote ? $"{x.Kind} from Files, 1 or 0" : x.SoundTrack > 0 ? $"Sound {x.SoundTrack + 1} of the video, measured by the analyzer" : "Measured by the analyzer")));
        }

        private static Completion[] GetOptions(string statement) => statement switch
        {
            "var" => [new("label = \"\"", "The name next to the slider"), new("range = 0..10", "Both ends of the slider", "0..10")],
            "scene" => [new("visible = ", "Which pictures belong to the scene, instead of all above 0")],
            "film" => [new("max_length = 8min", "The best scenes until it is full", "8min")],
            _ => [],
        };
    }
}
