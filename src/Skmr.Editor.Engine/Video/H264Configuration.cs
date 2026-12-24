using Skmr.Editor.Engine.Bitstreams.H264;
using Skmr.Editor.Engine.Codecs;

namespace Skmr.Editor.Engine.Video
{
    /// <summary>
    /// The configuration of H.264 in MP4 and Matroska (AVCDecoderConfigurationRecord). Converts frames to the form that decoders need.
    /// </summary>
    internal class H264Configuration
    {
        private static readonly byte[] startCode = [0, 0, 0, 1];

        private readonly int lengthSize;
        private readonly byte[] parameterSets;

        public int Width { get; }
        public int Height { get; }
        public ColorFormat ColorFormat { get; }

        public H264Configuration(byte[] data)
        {
            if (data.Length < 7 || data[0] != 1) throw new InvalidDataException("The H.264 configuration of the video is invalid");
            lengthSize = (data[4] & 0b11) + 1;

            var output = new MemoryStream();
            var position = 5;
            var sequences = ReadUnits(data, ref position, data[position++] & 0b11111);
            var pictures = ReadUnits(data, ref position, data[position++]);
            foreach (var unit in sequences.Concat(pictures))
            {
                output.Write(startCode);
                output.Write(unit);
            }
            parameterSets = output.ToArray();

            if (sequences.Count == 0) throw new NotSupportedException("The H.264 configuration of the video has no sequence parameters");
            var parameters = new SequenceParameters(sequences[0], readPicture: true);
            if (parameters.ChromaFormat != 1 || parameters.LumaBitDepth != 8 || parameters.ChromaBitDepth != 8)
            {
                throw new NotSupportedException("Only H.264 videos with 4:2:0 and 8 bits are supported");
            }
            if (parameters.IsInterlaced) throw new NotSupportedException("Interlaced videos are not supported");

            Width = parameters.Width;
            Height = parameters.Height;
            ColorFormat = new ColorFormat(GetMatrix(parameters), parameters.IsFullRange);
        }

        public byte[] ToAnnexB(byte[] frame, bool isKeyFrame)
        {
            var result = new MemoryStream(frame.Length + parameterSets.Length + 32);
            if (isKeyFrame) result.Write(parameterSets);
            foreach (var unit in NalUnit.SplitByLength(frame, lengthSize))
            {
                result.Write(startCode);
                result.Write(unit.Data);
            }
            return result.ToArray();
        }

        public bool IsInstantRefresh(byte[] frame)
        {
            return NalUnit.SplitByLength(frame, lengthSize).Any(x => x.Type == NalUnit.InstantRefresh);
        }

        // Videos without this information usually follow the rule of players: HD uses BT.709
        private static ColorMatrix GetMatrix(SequenceParameters parameters) => parameters.MatrixCoefficients switch
        {
            1 => ColorMatrix.Bt709,
            4 or 5 or 6 => ColorMatrix.Bt601,
            9 or 10 => ColorMatrix.Bt2020,
            _ => parameters.Height >= 720 ? ColorMatrix.Bt709 : ColorMatrix.Bt601,
        };

        private static List<byte[]> ReadUnits(byte[] data, ref int position, int count)
        {
            var result = new List<byte[]>();
            for (int i = 0; i < count; i++)
            {
                if (position + 2 > data.Length) throw new InvalidDataException("The H.264 configuration of the video is invalid");
                var length = data[position] << 8 | data[position + 1];
                position += 2;
                if (position + length > data.Length) throw new InvalidDataException("The H.264 configuration of the video is invalid");
                result.Add(data[position..(position + length)]);
                position += length;
            }
            if (position >= data.Length && result.Count == 0) throw new InvalidDataException("The H.264 configuration of the video is invalid");
            return result;
        }
    }
}
