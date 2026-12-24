namespace Skmr.Editor.Engine.Containers.Formats
{
    public interface IAudioFormat : ITrackFormat
    {
        int SampleRate { get; }
        int Channels { get; }

        /// <summary>Samples at the beginning that the encoder added and that are not played</summary>
        int Delay { get; }

        /// <summary>Samples that have to be decoded after seeking until the output is correct</summary>
        int SeekPreRoll { get; }

        /// <returns>Samples per channel in this frame</returns>
        int GetDuration(ReadOnlySpan<byte> frame);
    }
}
