using System.Globalization;
using System.Text.RegularExpressions;

namespace Skmr.Editor.Engine.Containers
{
    /// <param name="Latitude">In degrees, positive in the north</param>
    /// <param name="Longitude">In degrees, positive in the east</param>
    public readonly record struct GeoPosition(double Latitude, double Longitude)
    {
        // The other notations of the standard, with minutes and seconds, have more digits in front of the dot
        private static readonly Regex iso6709 = new(@"^([+-][0-9]{2}(?:\.[0-9]+)?)([+-][0-9]{3}(?:\.[0-9]+)?)(?![0-9.])", RegexOptions.CultureInvariant);

        /// <param name="text">For example "+52.5200+013.4050+034.000/"</param>
        internal static GeoPosition? Parse(string text)
        {
            var match = iso6709.Match(text);
            if (!match.Success) return null;
            return Create(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
        }

        /// <returns>null for impossible values, and for 0, 0, which devices without a position write</returns>
        internal static GeoPosition? Create(double latitude, double longitude)
        {
            if (!(Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180) || latitude == 0 && longitude == 0) return null;
            return new GeoPosition(latitude, longitude);
        }
    }

    /// <summary>What a file says about how it was made. Everything is null if the file does not contain it.</summary>
    public record RecordingInfo
    {
        /// <summary>With the time zone of the place if the file contains it, otherwise with the one of this computer</summary>
        public DateTimeOffset? Date { get; init; }
        public string? Title { get; init; }

        /// <summary>Manufacturer and model</summary>
        public string? Device { get; init; }
        public string? Software { get; init; }
        public GeoPosition? Position { get; init; }

        /// <returns>null for an empty text</returns>
        internal static string? Clean(string? text) => text?.Trim('\0', ' ', '\r', '\n', '\t') is { Length: > 0 } result ? result : null;

        /// <summary>Many models already begin with the manufacturer.</summary>
        internal static string? GetDevice(string? make, string? model)
        {
            (make, model) = (Clean(make), Clean(model));
            if (make is null || model is null) return model ?? make;
            return model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}";
        }

        /// <summary>Apple only writes the number of the version.</summary>
        internal static string? GetSoftware(string? software, string? model)
        {
            var isPhone = model?.StartsWith("iPhone") == true || model?.StartsWith("iPad") == true;
            return software is not null && isPhone && char.IsAsciiDigit(software[0]) ? "iOS " + software : software;
        }

        internal static DateTimeOffset? ParseDate(string? text)
        {
            // A year alone would become the first of January
            text = text?.Trim();
            if (!(text?.Length >= 10) || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date)) return null;
            // UTC is not the time zone of the place
            return text.EndsWith('Z') ? date.ToLocalTime() : date;
        }
    }
}
