using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.Analyzer.Video;
using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Analyzer
{
    /// <summary>Everything the analyzer can do. A new one only has to be added here, and to the profiles that use it.</summary>
    public static class Analyzers
    {
        private static readonly DataInfo[] healthbars = [new("Healthbar", DataKind.Feature)];

        public static AnalyzerInfo Motion { get; } = new MeasurementInfo("motion", "Motion", "How much the picture changes. Cuts and hectic movements have high values.",
            [new(Video.Motion.MeasurementName, DataKind.Measurement)], () => new Motion());

        public static AnalyzerInfo Loudness { get; } = new SoundMeasurementInfo("loudness", "Loudness", "How loud the sound is, from 0 for silence to 60 for the loudest possible sound.",
            [new(Audio.Loudness.MeasurementName, DataKind.Measurement)], () => new Loudness());

        public static AnalyzerInfo LostArkHealthbars { get; } = new VisionInfo("lostark.healthbars", "Health bars, Lost Ark", "Searches for the red bars above the enemies. The border of the picture is left out, because the menus of the game are red there as well.",
            healthbars, () => new LostArk());

        public static IReadOnlyList<AnalyzerInfo> All { get; } =
        [
            Motion,
            Loudness,
            LostArkHealthbars,
            new VisionInfo("leagueoflegends.healthbars", "Health bars, League of Legends", "Searches for the bars above the champions.", healthbars, null),
            new VisionInfo("valorant.healthbars", "Health bars, Valorant", "Searches for the outlines of the enemies.", healthbars, null),
        ];

        /// <returns>null if it does not exist in this version</returns>
        public static AnalyzerInfo? Find(string id) => All.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }
}
