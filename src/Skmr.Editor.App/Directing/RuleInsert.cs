using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Directing
{
    /// <summary>New lines for a rule file</summary>
    /// <param name="Line">Index of the line before which they are inserted, can be behind the last one</param>
    /// <param name="Text">Complete lines</param>
    /// <param name="Argument">The part of the text that is usually changed next</param>
    public record RuleInsert(int Line, string Text, string Argument)
    {
        /// <summary>Uses a filter for the track at the line, or for the closest one above it.</summary>
        /// <param name="line">Index of the line</param>
        public static RuleInsert CreateFilter(RuleFile rules, Filter filter, int line)
        {
            var text = $"    |> {filter.Name}({filter.Example})";
            var tracks = rules.Definitions.Where(x => x.Kind == DefinitionKind.Track).ToArray();
            var track = tracks.LastOrDefault(x => x.Line <= line + 1) ?? tracks.FirstOrDefault();
            if (track is not null) return new RuleInsert(track.LastLine, text, filter.Example);
            var name = GetFreeName(rules, "smooth");
            return CreateStatement(rules, line, $"track {name} = Track::Motion\n{text}", filter.Example);
        }

        public static RuleInsert CreateTrack(RuleFile rules, DataInfo data, int line)
        {
            var name = GetFreeName(rules, data.Name.ToLowerInvariant());
            return CreateStatement(rules, line, $"track {name} = {GetText(data)}", name);
        }

        /// <summary>Below the other ones, because it has to be above its use</summary>
        public static RuleInsert CreateVariable(RuleFile rules)
        {
            var name = GetFreeName(rules, "limit");
            var text = $"var {name}: f32 = 1 {{\n    label = \"Limit\"\n    range = 0..10\n}}";
            var lines = rules.Text.Split('\n');
            if (rules.Definitions.LastOrDefault(x => x.Kind == DefinitionKind.Variable) is { } last) return Separate(lines, last.LastLine, text, name);
            // A comment belongs to the statement below it
            var line = (rules.Definitions.FirstOrDefault()?.Line ?? lines.Length + 1) - 1;
            while (line > 0 && line < lines.Length && lines[line - 1].TrimStart().StartsWith("//")) line--;
            return Separate(lines, line, text, name);
        }

        public static RuleInsert CreateScene(RuleFile rules)
        {
            var name = GetFreeName(rules, "part");
            var value = rules.Definitions.LastOrDefault(x => x.Kind == DefinitionKind.Track)?.Name ?? "Track::Motion";
            return CreateStatement(rules, int.MaxValue, $"scene {name} = {value}", name);
        }

        /// <summary>As it is written in a rule file</summary>
        public static string GetText(DataInfo data) => data.Kind == DataKind.Feature ? $"count({data.FullName})" : data.FullName;

        // After the statement at the line, or at the end
        private static RuleInsert CreateStatement(RuleFile rules, int line, string text, string argument)
        {
            var lines = rules.Text.Split('\n');
            var current = rules.Definitions.FirstOrDefault(x => x.Line <= line + 1L && x.LastLine >= line + 1L);
            var index = current?.LastLine ?? lines.Length;
            // The empty lines at the end stay there
            if (current is null) while (index > 0 && string.IsNullOrWhiteSpace(lines[index - 1])) index--;
            return Separate(lines, index, text, argument);
        }

        private static RuleInsert Separate(IReadOnlyList<string> lines, int line, string text, string argument)
        {
            if (line > 0 && !string.IsNullOrWhiteSpace(lines[line - 1])) text = "\n" + text;
            if (line < lines.Count && !string.IsNullOrWhiteSpace(lines[line])) text += "\n";
            return new RuleInsert(line, text, argument);
        }

        private static string GetFreeName(RuleFile rules, string name)
        {
            var result = name;
            for (int i = 2; RuleFile.IsReserved(result) || rules.Definitions.Any(x => x.Name == result); i++) result = name + i;
            return result;
        }
    }
}
