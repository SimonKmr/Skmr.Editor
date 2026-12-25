namespace Skmr.Editor.Director.Rules.Filters
{
    /// <summary>
    /// Makes selected parts longer on both sides. The added pictures get the value from the edge of the part,
    /// the higher one between two parts.
    /// </summary>
    public class Margin(TimeSpan length) : ITrackFilter
    {
        public IReadOnlyList<float?> Apply(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values)
        {
            var result = values.ToArray();
            Extend(Enumerable.Range(0, values.Count), (picture, edge) => GetCenter(picture) - edge.End);
            Extend(Enumerable.Range(0, values.Count).Reverse(), (picture, edge) => edge.Start - GetCenter(picture));
            return result;

            void Extend(IEnumerable<int> indices, Func<TimeRange, TimeRange, TimeSpan> getDistance)
            {
                int? edge = null;
                foreach (var i in indices)
                {
                    if (Selection.IsSelected(values[i])) edge = i;
                    else if (edge is { } j && getDistance(pictures[i], pictures[j]) < length) result[i] = Math.Max(result[i] ?? 0, values[j]!.Value);
                }
            }
        }

        public string? Explain(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values, int picture)
        {
            if (Selection.IsSelected(values[picture])) return "only adds something around a part";
            if (!Selection.IsSelected(Apply(pictures, values)[picture])) return "no part is close enough";

            var parts = Selection.GetRanges(pictures, values);
            var (before, after) = (parts.Where(x => x.End <= pictures[picture].Start), parts.Where(x => x.Start >= pictures[picture].End));
            var center = GetCenter(pictures[picture]);
            List<string> reasons = [];
            if (before.Any() && center - before.Last().End < length) reasons.Add($"a part ended at {Texts.WriteTime(before.Last().End)}");
            if (after.Any() && after.First().Start - center < length) reasons.Add($"a part begins at {Texts.WriteTime(after.First().Start)}");
            return string.Join(", ", reasons);
        }

        // A picture that is only partly within the margin is added if most of it is
        private static TimeSpan GetCenter(TimeRange picture) => (picture.Start + picture.End) / 2;
    }
}
