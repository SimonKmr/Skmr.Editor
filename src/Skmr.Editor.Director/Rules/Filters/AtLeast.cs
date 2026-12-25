namespace Skmr.Editor.Director.Rules.Filters
{
    /// <summary>Keeps values that reach the limit, all others become 0 and are therefore not selected.</summary>
    public class AtLeast(float limit) : ITrackFilter
    {
        public float Limit => limit;

        public IReadOnlyList<float?> Apply(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values) =>
            values.Select(x => x < limit ? 0 : x).ToArray();

        public string? Explain(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values, int picture)
            => values[picture] is { } value ? value < limit ? "below the limit" : "reaches the limit" : null;
    }
}
