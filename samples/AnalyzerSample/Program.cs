using Skmr.Editor.Analyzer.ComputerVision;
using Skmr.Editor.Analyzer.Evaluation;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director;
using Skmr.Editor.Engine.Video;
using System.Globalization;

if (args.Length < 2)
{
    Console.WriteLine("""
        AnalyzerSample <video> healthbars [minimum number, 1]
        AnalyzerSample <video> calm [maximum motion in percent, 0.5]
        AnalyzerSample <video> hectic [minimum motion in percent, 5]
        """);
    return;
}

var path = args[0];
float? limit = args.Length > 2 ? float.Parse(args[2], CultureInfo.InvariantCulture) : null;

// The slow part is only done once per video, delete the file to repeat it
var analysisPath = path + ".analysis.json";
if (!File.Exists(analysisPath))
{
    var progress = new Progress<double>(x => Console.Write($"\rAnalyzing {x:P0} "));
    FeatureExtractor.Analyze(VideoFile.Open(path), [new LostArk()], [new Motion()], TimeSpan.FromSeconds(0.2), progress).Save(analysisPath);
    Console.WriteLine();
}
var analysis = VideoAnalysis.Load(analysisPath);

var finder = args[1] switch
{
    "healthbars" => new SceneFinder(new FeatureCountScoring("Healthbar")) { MinimumScore = limit ?? 1 },
    "calm" => new SceneFinder(new MeasurementScoring(Motion.MeasurementName) { Maximum = limit ?? 0.5f }) { MaximumGap = TimeSpan.Zero, Margin = TimeSpan.Zero },
    "hectic" => new SceneFinder(new MeasurementScoring(Motion.MeasurementName) { Minimum = limit ?? 5 }),
    _ => throw new ArgumentException($"Unknown search '{args[1]}'"),
};

var scenes = finder.FindScenes(analysis);
foreach (var scene in scenes)
{
    Console.WriteLine($@"{scene.Start:hh\:mm\:ss\.f} - {scene.End:hh\:mm\:ss\.f}, score {scene.Score}");
}

var total = TimeSpan.FromSeconds(scenes.Sum(x => x.Duration.TotalSeconds));
Console.WriteLine($@"{scenes.Count} scenes, {total:hh\:mm\:ss} of {analysis.Duration:hh\:mm\:ss}");
