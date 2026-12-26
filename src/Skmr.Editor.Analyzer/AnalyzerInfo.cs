using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.Analyzer.Video;
using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Analyzer
{
    /// <summary>Describes something that can be measured or searched for in a file. All of them are in <see cref="Analyzers"/>.</summary>
    /// <param name="Id">Is saved in profiles and must not change</param>
    /// <param name="Description">What it does, for the user</param>
    /// <param name="Data">What the analysis contains afterwards</param>
    public abstract record AnalyzerInfo(string Id, string Name, string Description, IReadOnlyList<DataInfo> Data)
    {
        /// <summary>false if it is only planned or not finished yet, an analysis can not use it</summary>
        public virtual bool IsAvailable => true;
    }

    /// <summary>Searches every picture for things at certain positions</summary>
    /// <param name="Create">null as long as it is not finished</param>
    public record VisionInfo(string Id, string Name, string Description, IReadOnlyList<DataInfo> Data, Func<IVision>? Create) : AnalyzerInfo(Id, Name, Description, Data)
    {
        public override bool IsAvailable => Create is not null;
    }

    /// <summary>Describes every picture with a number</summary>
    public record MeasurementInfo(string Id, string Name, string Description, IReadOnlyList<DataInfo> Data, Func<IMeasurement> Create) : AnalyzerInfo(Id, Name, Description, Data);

    /// <summary>Describes the sound of every picture with a number</summary>
    public record SoundMeasurementInfo(string Id, string Name, string Description, IReadOnlyList<DataInfo> Data, Func<ISoundMeasurement> Create) : AnalyzerInfo(Id, Name, Description, Data);
}
