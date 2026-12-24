using Skmr.Editor.Engine.Bitstreams.AV1;
using Skmr.Editor.Engine.Containers.Mp4;

namespace Skmr.Editor.Engine.Containers.Formats
{
    public class Av1Format : IVideoFormat
    {
        //https://aomediacodec.github.io/av1-isobmff/
        //https://github.com/ietf-wg-cellar/matroska-specification/blob/master/codec/av1.md
        private byte[]? configuration;

        public string Mp4SampleEntry => "av01";
        public string Mp4Brand => "av01";
        public string MatroskaCodecId => "V_AV1";

        // Every packet contains exactly one displayed frame
        public bool CanReorderFrames => false;

        public VideoSample Read(ReadOnlySpan<byte> frame)
        {
            var unit = new TemporalUnit(frame);
            if (unit.IsKeyFrame) configuration ??= unit.CreateCodecConfiguration();
            return new VideoSample(unit.Data, unit.IsKeyFrame);
        }

        public byte[] CreateMp4Configuration()
        {
            return new AtomBuilder().Atom("av1C", x => x.Bytes(CreateMatroskaConfiguration())).ToArray();
        }

        public byte[] CreateMatroskaConfiguration()
        {
            return configuration ?? throw new InvalidOperationException("The configuration requires a key frame");
        }
    }
}
