using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>One attempt to read a passage aloud. All times are in seconds.</summary>
    public class Take(string path, int number, string text, double length)
    {
        public const double MinimumLength = 0.1;

        /// <summary>Of the WAV file</summary>
        public string Path => path;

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
            var minimum = Math.Min(MinimumLength, length);
            start = Math.Clamp(start, 0, length);
            end = Math.Clamp(end, 0, length);
            if (isStart) start = Math.Min(start, Math.Max(0, end - minimum));
            End = Math.Clamp(end, Math.Min(length, start + minimum), length);
            Start = start;
        }
    }

    /// <summary>The takes of a passage of the script</summary>
    public class Recording
    {
        /// <summary>At least one, the oldest one is first</summary>
        public List<Take> Takes { get; } = [];

        /// <summary>One of the takes, null only as long as there are none</summary>
        public Take? Used { get; set; }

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
            var words = passages.Select(GetWords).ToArray();
            var takes = recordings.Select(x => x.Takes.Select(y => (Words: GetWords(y.Text), IsUsed: y == x.Used)).ToArray()).ToArray();
            var result = new Recording?[passages.Count];
            var remaining = Enumerable.Range(0, recordings.Count).ToHashSet();

            // Unchanged passages first, then the most similar ones
            Assign(1);
            Assign(MinimumSimilarity);
            return result;

            void Assign(double minimum)
            {
                var pairs = from passage in Enumerable.Range(0, passages.Count)
                            where result[passage] is null
                            from recording in remaining
                            let similarity = takes[recording].Select(x => minimum < 1 ? GetSimilarity(words[passage], x.Words)
                                : words[passage].SequenceEqual(x.Words) ? x.IsUsed ? 2 : 1 : 0).DefaultIfEmpty(0).Max()
                            where similarity >= minimum
                            orderby similarity descending, Math.Abs(passage + 1 - recordings[recording].Passage), passage
                            select (passage, recording);
                foreach (var (passage, recording) in pairs.ToArray())
                {
                    if (result[passage] is null && remaining.Remove(recording)) result[passage] = recordings[recording];
                }
            }
        }

        private static string[] GetWords(string text)
        {
            var words = text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => new string(x.Where(char.IsLetterOrDigit).ToArray())).Where(x => x.Length > 0).ToArray();
            return words.Length > 0 ? words : [text.Trim()];
        }

        private static double GetSimilarity(string[] first, string[] second)
        {
            var counts = first.GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
            var common = second.GroupBy(x => x).Sum(x => Math.Min(x.Count(), counts.GetValueOrDefault(x.Key)));
            return 2.0 * common / (first.Length + second.Length);
        }
    }
}
