namespace Skmr.Editor.Director.Rules.Filters
{
    /// <summary>
    /// Replaces every value by the average around it. This closes gaps, removes short flashes, and moments with
    /// high values last longer than others.
    /// </summary>
    /// <param name="window">Half of it lies before the picture, the other half after it</param>
    public class MovingAverage(TimeSpan window) : ITrackFilter
    {
        public IReadOnlyList<float?> Apply(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values)
        {
            if (window <= TimeSpan.Zero) return values;

            var result = new float?[values.Count];
            int first = 0, next = 0, count = 0;
            double sum = 0;
            for (int i = 0; i < values.Count; i++)
            {
                for (; next < values.Count && pictures[next].Start < pictures[i].Start + window / 2; next++)
                {
                    if (values[next] is { } added) (sum, count) = (sum + added, count + 1);
                }
                for (; pictures[first].Start < pictures[i].Start - window / 2; first++)
                {
                    if (values[first] is { } removed) (sum, count) = (sum - removed, count - 1);
                }
                // Unknown values are left out
                result[i] = count == 0 ? null : (float)(sum / count);
            }
            return result;
        }
    }
}
