using Skmr.Editor.Analyzer.Video;
using Skmr.Editor.Engine.Audio;

namespace Skmr.Editor.Analyzer.Audio
{
    /// <summary>
    /// Describes the sound at a moment with a number, like <see cref="IMeasurement"/> for pictures.
    /// An instance belongs to one video, because it can compare the parts of the sound.
    /// </summary>
    public interface ISoundMeasurement
    {
        string Name { get; }

        /// <summary>Called for all analyzed pictures in the order of the video.</summary>
        /// <param name="samples">
        /// The sound from this picture until the next one. Interleaved with <see cref="AudioMixer.Channels"/>
        /// and <see cref="AudioMixer.SampleRate"/>, 1 is the maximum
        /// </param>
        /// <returns>null if there is no value for this part</returns>
        float? Measure(ReadOnlySpan<float> samples);
    }
}
