using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Directing
{
    /// <summary>A passage of the script with everything that belongs to it</summary>
    /// <param name="Take">null if it was not recorded yet</param>
    /// <param name="Items">What is written before it in the script, for example its heading. After the last passage nothing follows, so that belongs to it as well.</param>
    /// <param name="Entry">What was chosen for it, null if nothing was</param>
    public record PlanPassage(int Number, string Text, Take? Take, IReadOnlyList<ScriptItem> Items, PlanEntry? Entry)
    {
        private const double WordsPerSecond = 2.5;

        /// <summary>A new part of the video begins</summary>
        public bool IsSection => Items.Any(x => x is HeadingItem);

        /// <summary>In seconds, an estimate if it was not recorded yet</summary>
        public double Length { get; } = Take?.UsedLength ?? Math.Max(1, Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length / WordsPerSecond);

        /// <summary>All passages of the script</summary>
        public static IReadOnlyList<PlanPassage> Create(IReadOnlyList<ScriptItem> items, Project project)
        {
            var texts = items.OfType<PassageItem>().Select(x => x.Text).ToArray();
            var recordings = RecordingMatcher.Match(texts, project.Recordings);
            var entries = project.Plan.Match(texts);
            var result = new List<PlanPassage>();
            var before = new List<ScriptItem>();
            foreach (var item in items)
            {
                if (item is not PassageItem passage)
                {
                    before.Add(item);
                    continue;
                }
                var i = result.Count;
                result.Add(new(passage.Number, passage.Text, recordings[i]?.Used, before, entries[i]));
                before = [];
            }
            if (before.Count > 0 && result.Count > 0) result[^1] = result[^1] with { Items = [.. result[^1].Items, .. before] };
            return result;
        }
    }
}
