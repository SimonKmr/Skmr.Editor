using Skmr.Editor.Engine.Bitstreams.AAC;
using Skmr.Editor.Engine.Containers.Mp4;

namespace Skmr.Editor.Engine.Containers.Formats
{
    /// <summary>
    /// AAC frames without ADTS headers.
    /// </summary>
    /// <param name="config">Configuration of the encoder or of the source</param>
    /// <param name="delay">Delay of the encoder in samples</param>
    public class AacFormat(AudioSpecificConfig config, int delay = 1024) : IAudioFormat
    {
        public string Mp4SampleEntry => "mp4a";
        public string MatroskaCodecId => "A_AAC";
        public int SampleRate => config.SampleRate;
        public int Channels => config.Channels;
        public int Delay => delay;
        public int SeekPreRoll => 0;

        public int GetDuration(ReadOnlySpan<byte> frame) => config.FrameSize;

        public byte[] CreateMatroskaConfiguration() => config.ToArray();

        public byte[] CreateMp4Configuration()
        {
            // ISO/IEC 14496-1, each descriptor consists of a tag, its size and the content
            const int elementaryStream = 3, decoderConfig = 4, decoderSpecificInfo = 5, syncLayer = 6;

            var data = config.ToArray();
            var specific = new AtomBuilder().Byte(decoderSpecificInfo).Byte(data.Length).Bytes(data).ToArray();
            var decoder = new AtomBuilder()
                .Byte(decoderConfig).Byte(13 + specific.Length)
                .Byte(0x40) // MPEG-4 audio
                .Byte(0x15) // audio stream
                .Zeros(3 + 4 + 4) // buffer size and bitrates are unknown
                .Bytes(specific)
                .ToArray();

            return new AtomBuilder().FullAtom("esds", 0, 0, x => x
                .Byte(elementaryStream).Byte(3 + decoder.Length + 3)
                .Zeros(3)
                .Bytes(decoder)
                .Byte(syncLayer).Byte(1).Byte(2)) // predefined for MP4
                .ToArray();
        }
    }
}
