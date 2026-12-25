using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.Analyzer.Video;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules;
using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Engine.Video;

if (args.Length < 2)
{
    Console.WriteLine("""
        AnalyzerSample <video> <rules> [variable=value ...]
        For example: AnalyzerSample video.mp4 Rules/fight.rules limit=0.8 smoothing=20s
        """);
    return;
}

var path = args[0];
// The slow part is only done once per video, delete the file to repeat it
var analysisPath = VideoAnalysis.GetPath(path);
if (!File.Exists(analysisPath))
{
    var progress = new Progress<double>(x => Console.Write($"\rAnalyzing {x:P0} "));
    var pictures = FeatureExtractor.Analyze(VideoFile.Open(path), [new LostArk()], [new Motion()], TimeSpan.FromSeconds(0.2), progress);
    SoundExtractor.Analyze(pictures, AudioFile.Open(path), [new Loudness()]).Save(analysisPath);
    Console.WriteLine();
}
var analysis = VideoAnalysis.Load(analysisPath);

var rules = RuleFile.Parse(File.ReadAllText(args[1]), analysis.Data);
foreach (var change in args.Skip(2))
{
    if (rules.Problems.Count > 0) break;
    if (change.Split('=', 2) is not [var name, var value] || rules.Variables.All(x => x.Name != name))
    {
        Console.WriteLine($"'{change}' has to be variable=value, there are: {string.Join(", ", rules.Variables.Select(x => x.Name))}");
        return;
    }
    rules = rules.Change(name, value);
}
if (rules.Problems.Count > 0)
{
    foreach (var problem in rules.Problems) Console.WriteLine($"{args[1]}:{problem}");
    return;
}

var result = rules.Direct(analysis);
foreach (var scene in result.Scenes)
{
    Console.WriteLine($@"{scene.Range.Start:hh\:mm\:ss\.f} - {scene.Range.End:hh\:mm\:ss\.f} {scene.Name}, score {scene.Score:0.00}{(scene.IsInFilm ? "" : ", no space in the film")}");
}

var total = TimeSpan.FromSeconds(result.Clips.Sum(x => x.Duration.TotalSeconds));
Console.WriteLine($@"{result.Clips.Count} clips, {total:hh\:mm\:ss} of {analysis.Duration:hh\:mm\:ss}");
