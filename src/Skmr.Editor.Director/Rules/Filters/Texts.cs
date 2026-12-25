using System.Globalization;

namespace Skmr.Editor.Director.Rules.Filters
{
    /// <summary>For the explanations of the filters</summary>
    internal static class Texts
    {
        // Small values are normal, such as the motion of a camera on a tripod
        public static string Write(float value) => value.ToString(Math.Abs(value) switch
        {
            0 => "0",
            < 0.0001f => "0.0e0",
            < 0.01f => "0.#####",
            _ => "0.##",
        }, CultureInfo.InvariantCulture);
        public static string WriteLength(TimeSpan length) => string.Create(CultureInfo.InvariantCulture, $"{length.TotalSeconds:0.##} s");

        /// <summary>A time in the video, such as 0:03.4</summary>
        public static string WriteTime(TimeSpan time)
        {
            var tenths = (long)Math.Round(time.TotalSeconds * 10);
            return string.Create(CultureInfo.InvariantCulture, $"{(tenths >= 36000 ? $"{tenths / 36000}:{tenths / 600 % 60:00}" : tenths / 600)}:{tenths / 10 % 60:00}.{tenths % 10}");
        }
    }
}
