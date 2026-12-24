namespace Skmr.Editor.Director.Rules
{
    /// <summary>For filters: a picture is selected by a track if its value is above 0. Unknown values select nothing.</summary>
    internal static class Selection
    {
        public static bool IsSelected(float? value) => value > 0;

        /// <returns>The connected parts, in the order of the video</returns>
        public static IReadOnlyList<TimeRange> GetRanges(IReadOnlyList<TimeRange> pictures, IReadOnlyList<float?> values) =>
            TimeRange.Merge(pictures.Where((_, i) => IsSelected(values[i])));
    }
}
