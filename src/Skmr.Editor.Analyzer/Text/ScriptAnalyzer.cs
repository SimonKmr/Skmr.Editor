using System.Text.RegularExpressions;

namespace Skmr.Editor.Analyzer.Text
{
    /// <summary>
    /// Divides a script that is written in Markdown into headings, passages and files. The text of the blocks
    /// is what is read aloud, therefore it does not contain formats, code and comments.
    /// </summary>
    public static partial class ScriptAnalyzer
    {
        public static IReadOnlyList<ScriptBlock> Analyze(string script)
        {
            script = script.Replace("\r\n", "\n").Replace('\r', '\n');
            script = Comments().Replace(Properties().Replace(script, ""), "");

            var blocks = new List<ScriptBlock>();
            var lines = new List<string>();
            var files = new List<ScriptFile>();
            string? fence = null;

            // Files inside of a passage come after it
            void Complete()
            {
                var text = string.Join("", lines).Trim();
                if (text.Length > 0) blocks.Add(new ScriptPassage(text));
                blocks.AddRange(files);
                lines.Clear();
                files.Clear();
            }

            foreach (var source in script.Split('\n'))
            {
                var line = source.Trim();
                if (fence is not null)
                {
                    if (line.StartsWith(fence) && line.Trim(fence[0]).Length == 0) fence = null;
                    continue;
                }
                if (Fence().Match(line) is { Success: true } opened)
                {
                    Complete();
                    fence = opened.Value;
                    continue;
                }

                line = Quote().Replace(line, "");
                if (line.Length == 0 || Divider().IsMatch(line))
                {
                    Complete();
                    continue;
                }

                foreach (Match match in Embed().Matches(line))
                {
                    var isWiki = match.Groups["wiki"].Success;
                    var link = isWiki ? match.Groups["wiki"].Value.Split('|', '#')[0].TrimEnd('\\').Trim() : match.Groups["link"].Value;
                    if (!isWiki && !link.Contains("://")) link = Uri.UnescapeDataString(link);
                    if (link.Length > 0) files.Add(new ScriptFile(link));
                }
                line = Embed().Replace(line, "").Trim();
                if (line.Length == 0) continue;

                if (Heading().Match(line) is { Success: true } heading)
                {
                    var found = files.ToArray();
                    files.Clear();
                    Complete();
                    var text = GetPlainText(heading.Groups["text"].Value);
                    if (text.Length > 0) blocks.Add(new ScriptHeading(heading.Groups["level"].Length, text));
                    files.AddRange(found);
                    Complete();
                    continue;
                }

                // Every item of a list stays in its own line
                var item = Item().Match(line);
                var plain = GetPlainText(line[item.Length..]);
                if (plain.Length > 0) lines.Add((item.Success ? "\n" : " ") + plain);
            }
            Complete();
            return blocks;
        }

        private static string GetPlainText(string text)
        {
            text = Footnote().Replace(text, "");
            text = WikiLink().Replace(text, x => x.Groups["name"].Success ? x.Groups["name"].Value : x.Groups["link"].Value);
            text = Link().Replace(text, "${text}");
            // Several formats can be around the same word
            for (string? old = null; old != text;)
            {
                old = text;
                text = Format().Replace(text, "${text}");
            }
            return Escape().Replace(text, "$1").Trim();
        }

        // Settings at the beginning of a note, they do not belong to the text
        [GeneratedRegex(@"\A---[ \t]*\n(?:.*\n)*?---[ \t]*(?:\n|\z)")]
        private static partial Regex Properties();

        [GeneratedRegex(@"%%.*?%%|<!--.*?-->", RegexOptions.Singleline)]
        private static partial Regex Comments();

        [GeneratedRegex(@"^(?:`{3,}|~{3,})")]
        private static partial Regex Fence();

        [GeneratedRegex(@"^(?:>\s?)+(?:\[!\w+\][+-]?\s*)?")]
        private static partial Regex Quote();

        [GeneratedRegex(@"^(?:(?:-\s*){3,}|(?:\*\s*){3,}|(?:_\s*){3,})$")]
        private static partial Regex Divider();

        [GeneratedRegex(@"^(?<level>#{1,6})\s+(?<text>.*?)(?:\s+#+)?$")]
        private static partial Regex Heading();

        [GeneratedRegex(@"^(?:[-*+]|\d{1,9}[.)])\s+(?:\[.\]\s+)?")]
        private static partial Regex Item();

        // ![[Picture.png|300]] or ![Text](Folder/Picture.png "Title")
        [GeneratedRegex(@"!\[\[(?<wiki>[^\]]+)\]\]|!\[[^\]]*\]\(\s*(?:<(?<link>[^>]+)>|(?<link>(?:[^\s()]|\([^\s()]*\))+))(?:\s+[""'].*?[""'])?\s*\)")]
        private static partial Regex Embed();

        [GeneratedRegex(@"\[\[(?<link>[^\]|]+)(?:\|(?<name>[^\]]*))?\]\]")]
        private static partial Regex WikiLink();

        [GeneratedRegex(@"\[(?<text>[^\]]*)\]\([^)]*\)")]
        private static partial Regex Link();

        [GeneratedRegex(@"\[\^[^\]]+\]")]
        private static partial Regex Footnote();

        [GeneratedRegex(@"(?<!\\)(?:(?<mark>\*{1,3}|~~|==|`+)(?=\S)(?<text>.+?)(?<=[^\s\\])\k<mark>|(?<!\w)(?<mark>_{1,3})(?=\S)(?<text>.+?)(?<=[^\s\\])\k<mark>(?!\w))")]
        private static partial Regex Format();

        [GeneratedRegex(@"\\([\\`*_{}\[\]()#+\-.!~=|>])")]
        private static partial Regex Escape();
    }
}
