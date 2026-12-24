namespace Skmr.Editor.Engine.Containers.Formats
{
    /// <summary>
    /// Describes how a codec is stored in the containers. Implement <see cref="IVideoFormat"/> or
    /// <see cref="IAudioFormat"/> to support another codec, the writers do not need to be changed.
    /// </summary>
    public interface ITrackFormat
    {
        /// <summary>Four characters, for example "avc1"</summary>
        string Mp4SampleEntry { get; }

        /// <summary>The complete atom with the codec configuration, including its size and type</summary>
        byte[] CreateMp4Configuration();

        /// <summary>For example "V_MPEG4/ISO/AVC"</summary>
        string MatroskaCodecId { get; }

        /// <summary>Codec configuration in Matroska, empty if the codec does not need one</summary>
        byte[] CreateMatroskaConfiguration();
    }
}
