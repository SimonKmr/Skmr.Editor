using System.Text.Json;

namespace Skmr.Editor.Analyzer
{
    /// <summary>
    /// Which analyzers are used for a kind of recording. A folder remembers its profile in a file, which also applies to the folders in it that do not have their own one.
    /// </summary>
    /// <param name="Name">For the user</param>
    /// <param name="Analyzers">Their <see cref="AnalyzerInfo.Id"/>. The ones that do not exist in this version are ignored</param>
    public record AnalysisProfile(string Name, IReadOnlyList<string> Analyzers)
    {
        private static readonly JsonSerializerOptions options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };

        /// <summary>Used by every folder without a profile, it measures what every video has</summary>
        public static AnalysisProfile Standard { get; } = new("Standard", [Analyzer.Analyzers.Motion.Id, Analyzer.Analyzers.Loudness.Id]);

        /// <summary>The ones that exist without creating any</summary>
        public static IReadOnlyList<AnalysisProfile> Presets { get; } =
        [
            Standard,
            new("Gaming, Lost Ark", [.. Standard.Analyzers, Analyzer.Analyzers.LostArkHealthbars.Id]),
        ];

        /// <summary>The ones that can be used</summary>
        public IEnumerable<AnalyzerInfo> GetAnalyzers() => Analyzers.Select(Analyzer.Analyzers.Find).OfType<AnalyzerInfo>().Distinct().Where(x => x.IsAvailable);

        public virtual bool Equals(AnalysisProfile? other) => other is not null && Name == other.Name && Analyzers.SequenceEqual(other.Analyzers);

        public override int GetHashCode() => Name.GetHashCode();

        #region Folders

        /// <summary>Where a folder remembers its profile</summary>
        public static string GetPath(string folder) => Path.Combine(folder, "analysis.profile.json");

        /// <param name="folder">Complete path</param>
        /// <returns>The one of the folder itself, null if it has none</returns>
        /// <exception cref="InvalidDataException">The file is damaged</exception>
        /// <exception cref="IOException"/>
        /// <exception cref="UnauthorizedAccessException"/>
        public static AnalysisProfile? Load(string folder)
        {
            var path = GetPath(folder);
            if (!File.Exists(path)) return null;
            try
            {
                var profile = JsonSerializer.Deserialize<AnalysisProfile>(File.ReadAllText(path), options);
                if (profile is { Name: not null, Analyzers: not null } && profile.Analyzers.All(x => x is not null)) return profile;
            }
            catch (JsonException) { }
            throw new InvalidDataException($"The profile in {path} is damaged");
        }

        /// <summary>An existing file is only replaced when the new one is complete.</summary>
        /// <exception cref="IOException"/>
        /// <exception cref="UnauthorizedAccessException"/>
        public void Save(string folder)
        {
            var path = GetPath(folder);
            var temporary = path + ".part";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, options));
            File.Move(temporary, path, true);
        }

        #endregion
    }
}
