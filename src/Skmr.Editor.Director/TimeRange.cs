namespace Skmr.Editor.Director
{
    /// <summary>A part of a video</summary>
    public readonly record struct TimeRange(TimeSpan Start, TimeSpan End)
    {
        public TimeSpan Duration => End - Start;

        /// <summary>Combines ranges that touch or overlap</summary>
        /// <param name="ranges">Sorted by their start</param>
        public static IReadOnlyList<TimeRange> Merge(IEnumerable<TimeRange> ranges)
        {
            var result = new List<TimeRange>();
            foreach (var range in ranges)
            {
                if (result.Count > 0 && range.Start <= result[^1].End)
                {
                    var last = result[^1];
                    result[^1] = last with { End = range.End > last.End ? range.End : last.End };
                }
                else
                {
                    result.Add(range);
                }
            }
            return result;
        }
    }
}
