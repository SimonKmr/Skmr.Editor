namespace Skmr.Editor.Director.Rules.Filters
{
    /// <summary>Keeps values that reach the limit, all others become 0 and are therefore not selected.</summary>
    public class AtLeast(float limit) : ITrackFilter
    {
        public IReadOnlyList<float?> Apply(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values) =>
            values.Select(x => x < limit ? 0 : x).ToArray();
    }
}
