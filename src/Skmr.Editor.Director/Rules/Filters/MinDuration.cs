namespace Skmr.Editor.Director.Rules.Filters
{
    /// <summary>Sets selected parts to 0 that are too short.</summary>
    public class MinDuration(TimeSpan minimum) : ITrackFilter
    {
        public IReadOnlyList<float?> Apply(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values)
        {
            var tooShort = Selection.GetRanges(pictures, values).Where(x => x.Duration < minimum).ToArray();

            var result = values.ToArray();
            int part = 0;
            for (int i = 0; i < result.Length; i++)
            {
                while (part < tooShort.Length && tooShort[part].End <= pictures[i].Start) part++;
                if (part < tooShort.Length && Selection.IsSelected(values[i]) && tooShort[part].Start <= pictures[i].Start) result[i] = 0;
            }
            return result;
        }

        public string? Explain(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values, int picture)
        {
            if (!Selection.IsSelected(values[picture])) return "only removes parts that are too short";
            var time = pictures[picture].Start;
            var part = Selection.GetRanges(pictures, values).Last(x => x.Start <= time);
            return $"this part is {(part.Duration < minimum ? "only " : "")}{Texts.WriteLength(part.Duration)} long, from {Texts.WriteTime(part.Start)} to {Texts.WriteTime(part.End)}";
        }
    }
}
