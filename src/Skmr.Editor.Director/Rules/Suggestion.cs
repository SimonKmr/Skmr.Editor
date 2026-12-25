namespace Skmr.Editor.Director.Rules
{
    /// <summary>Finds what was probably meant by a typo</summary>
    internal static class Suggestion
    {
        /// <param name="message">The suggestion is added to it</param>
        public static RuleException CreateProblem(Position position, string message, string name, IEnumerable<string> known)
        {
            var suggestion = Find(name, known);
            return new RuleException(position, suggestion is null ? message : $"{message}, did you mean '{suggestion}'?", suggestion);
        }

        /// <summary>For something that can be right, but probably is not</summary>
        public static Problem CreateWarning(Position position, string message, string name, IEnumerable<string> known) => CreateProblem(position, message, name, known).Problem;

        /// <returns>null if nothing is similar</returns>
        private static string? Find(string name, IEnumerable<string> known)
        {
            var best = known.OrderBy(x => GetDistance(name, x)).FirstOrDefault();
            var maximum = Math.Max(name.Length < 4 ? 1 : 2, GetLastPart(name).Length / 3);
            return best is not null && GetDistance(name, best) <= maximum ? best : null;
        }

        // Also finds Track::Motion for motion
        private static int GetDistance(string name, string known)
        {
            var distance = GetLevenshteinDistance(GetLastPart(name), GetLastPart(known));
            return name.Contains("::") ? distance + GetLevenshteinDistance(GetFirstPart(name), GetFirstPart(known)) : distance;
        }

        private static string GetFirstPart(string name) => name.Split("::")[0].ToLowerInvariant();
        private static string GetLastPart(string name) => name.Split("::")[^1].ToLowerInvariant();

        // The number of letters that have to be inserted, removed or replaced
        private static int GetLevenshteinDistance(string a, string b)
        {
            var previous = Enumerable.Range(0, b.Length + 1).ToArray();
            for (int i = 1; i <= a.Length; i++)
            {
                var current = new int[b.Length + 1];
                current[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    var replaced = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                    current[j] = Math.Min(replaced, Math.Min(previous[j], current[j - 1]) + 1);
                }
                previous = current;
            }
            return previous[^1];
        }
    }
}
