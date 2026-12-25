using Skmr.Editor.Engine.Containers.Mp4;

namespace Skmr.Editor.Engine.Containers.Formats
{
    public class Vp8Format : IVideoFormat
    {
        //https://www.webmproject.org/vp9/mp4/
        private const int Bt709Primaries = 1, SrgbTransfer = 13, Bt601Matrix = 6;

        public string Mp4SampleEntry => "vp08";
        public string? Mp4Brand => null;
        public string MatroskaCodecId => "V_VP8";
        public bool CanReorderFrames => false;

        // Players would assume BT.709 for larger videos
        public VideoColor Color => new(SrgbTransfer, Bt601Matrix);

        public VideoSample Read(ReadOnlySpan<byte> frame)
        {
            if (frame.IsEmpty) throw new InvalidDataException("The VP8 frame is empty");
            return new VideoSample(frame.ToArray(), IsKeyFrame: (frame[0] & 1) == 0);
        }

        public byte[] CreateMp4Configuration()
        {
            const int bitDepth = 8, sharedColorPosition = 1;
            return new AtomBuilder().FullAtom("vpcC", 1, 0, x => x
                .Byte(0) // profile
                .Byte(0) // level, not defined for VP8
                .Byte(bitDepth << 4 | sharedColorPosition << 1)
                .Byte(Bt709Primaries).Byte(SrgbTransfer).Byte(Bt601Matrix)
                .Zeros(2)) // no additional data
                .ToArray();
        }

        public byte[] CreateMatroskaConfiguration() => [];
    }
}
