using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>One attempt to read a passage aloud. All times are in seconds.</summary>
    public class Take(string path, int number, string text, double length)
    {
        public const double MinimumLength = 0.1;

        // In whole parts of a second, rounding errors would look like an edit after the project was loaded again
        private const int Precision = 1000;

        /// <summary>Of the WAV file. It changes if the folder of the project was moved.</summary>
        public string Path { get; set; } = path;

        /// <summary>Matroska file with the picture of the webcam, MP4 in older projects, it begins at the same time as the sound. null if there is none.</summary>
        public string? Video { get; set; }

        /// <summary>Begins with 1 for every passage</summary>
        public int Number => number;

        /// <summary>What was read</summary>
        public string Text => text;

        /// <summary>Of the whole file</summary>
        public double Length => length;

        /// <summary>The used part of the file, without the silence at both ends</summary>
        public double Start { get; private set; }
        public double End { get; private set; } = length;

        public double UsedLength => End - Start;

        /// <param name="isStart">Which end follows if they are too close to each other</param>
        public void Trim(double start, double end, bool isStart = true)
        {
            var last = (int)(length * Precision);
            var minimum = Math.Min((int)(MinimumLength * Precision), last);
            var first = (int)Math.Clamp(Math.Round(start * Precision), 0, last);
            var second = (int)Math.Clamp(Math.Round(end * Precision), 0, last);
            first = Math.Min(first, isStart ? Math.Max(0, second - minimum) : last - minimum);
            second = Math.Max(second, first + minimum);
            Start = first / (double)Precision;
            End = second == last ? length : second / (double)Precision;
        }
    }

    /// <summary>The takes of a passage of the script</summary>
    public class Recording
    {
        /// <summary>At least one, the oldest one is first</summary>
        public List<Take> Takes { get; } = [];

        /// <summary>One of the takes, null only as long as there are none</summary>
        public Take? Used { get; set; }

        /// <summary>File of the script for which it was recorded, null if that was written in the project</summary>
        public string? Script { get; set; }

        /// <summary>Number of the passage when it was recorded, only to distinguish passages with the same text</summary>
        public int Passage { get; set; }
    }

    /// <summary>Finds the recordings again after the script was changed.</summary>
    public static class RecordingMatcher
    {
        // Compared to the number of words, below it is another passage
        private const double MinimumSimilarity = 0.5;

        /// <summary>Whether the same words are read, typography is not audible.</summary>
        public static bool IsSameText(string first, string second) => first == second || GetWords(first).SequenceEqual(GetWords(second));

        /// <param name="passages">The texts of all passages of the script</param>
        /// <returns>The recording of every passage, null if there is none</returns>
        public static Recording?[] Match(IReadOnlyList<string> passages, IReadOnlyList<Recording> recordings)
        {
            // Several takes of a passage usually have the same text
            var texts = new Dictionary<string, Words>();
            Words Get(string text) => texts.TryGetValue(text, out var found) ? found : texts[text] = new Words(GetWords(text));
            var words = passages.Select(Get).ToArray();
            var takes = recordings.Select(x => x.Takes.GroupBy(y => Get(y.Text)).Select(y => (Words: y.Key, IsUsed: y.Contains(x.Used))).ToArray()).ToArray();
            var result = new Recording?[passages.Count];
            var remaining = Enumerable.Range(0, recordings.Count).ToHashSet();

            // Unchanged passages first
            Assign((passage, recording) => takes[recording].Max(x => !words[passage].Key.Equals(x.Words.Key) ? 0 : x.IsUsed ? 2 : 1), 1);

            // Then the changed ones that are still between the same passages, so that a similar one does not get their recording
            var unchanged = Enumerable.Range(0, passages.Count).Where(x => result[x] is not null).ToArray();
            bool IsAtSamePlace(int passage, int recording)
            {
                var number = recordings[recording].Passage;
                var before = unchanged.Where(x => x < passage).Select(x => (int?)x).LastOrDefault();
                var after = unchanged.Where(x => x > passage).Select(x => (int?)x).FirstOrDefault();
                if (before is null && after is null) return number == passage + 1;
                return new[] { before, after }.Any(x => x is int other && number - result[other]!.Passage == passage - other);
            }
            double GetSimilarity(int passage, int recording) => takes[recording].Max(x => words[passage].GetSimilarity(x.Words));
            Assign((passage, recording) => IsAtSamePlace(passage, recording) ? GetSimilarity(passage, recording) : 0, MinimumSimilarity);
            Assign(GetSimilarity, MinimumSimilarity);
            return result;

            void Assign(Func<int, int, double> getSimilarity, double minimum)
            {
                var pairs = from passage in Enumerable.Range(0, passages.Count)
                            where result[passage] is null
                            from recording in remaining
                            let similarity = getSimilarity(passage, recording)
                            where similarity >= minimum
                            orderby similarity descending, Math.Abs(passage + 1 - recordings[recording].Passage), passage
                            select (passage, recording);
                foreach (var (passage, recording) in pairs.ToArray())
                {
                    if (result[passage] is null && remaining.Remove(recording)) result[passage] = recordings[recording];
                }
            }
        }

        private class Words(string[] words)
        {
            private readonly Dictionary<string, int> counts = words.GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());

            /// <summary>Is equal if the words are</summary>
            public string Key { get; } = string.Join(' ', words);

            /// <returns>1 if both contain the same words</returns>
            public double GetSimilarity(Words other)
            {
                var length = Count + other.Count;
                if (2.0 * Math.Min(Count, other.Count) / length < MinimumSimilarity) return 0;
                var common = 0;
                foreach (var (word, count) in counts)
                {
                    if (other.counts.TryGetValue(word, out var otherCount)) common += Math.Min(count, otherCount);
                }
                return 2.0 * common / length;
            }

            private int Count => words.Length;
        }

        private static string[] GetWords(string text)
        {
            var words = text.ToLowerInvariant().Replace('–', '-').Replace('−', '-').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => new string(x.Where((_, i) => IsAudible(x, i)).ToArray())).Where(x => x.Length > 0).ToArray();
            return words.Length > 0 ? words : [text.Trim()];
        }

        // 1.5 is read in another way than 15, and 10 % than 10
        private static bool IsAudible(string word, int index)
        {
            var character = word[index];
            bool IsDigit(int i) => i >= 0 && i < word.Length && char.IsDigit(word[i]);
            return character switch
            {
                '`' or '´' => false,
                '%' or '‰' or '#' or '&' or '@' or '/' => true,
                '.' or ',' or ':' => IsDigit(index - 1) && IsDigit(index + 1),
                '-' => IsDigit(index + 1) && !(index > 0 && char.IsLetter(word[index - 1])),
                // The parts of other characters, for example emojis, belong together
                _ => char.IsLetterOrDigit(character) || char.IsSymbol(character) || char.IsSurrogate(character),
            };
        }
    }
}
