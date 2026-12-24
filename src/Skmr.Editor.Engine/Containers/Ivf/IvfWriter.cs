using System.Buffers.Binary;
using System.Text;

namespace Skmr.Editor.Engine.Containers.Ivf
{
    /// <summary>
    /// Writes a single VP8, VP9 or AV1 video track to an IVF file.
    /// </summary>
    public class IvfWriter : VideoContainerWriter
    {
        //https://wiki.multimedia.cx/index.php/Duck_IVF
        private const int HeaderSize = 32;
        private const int FrameHeaderSize = 12;
        private const int FrameCountOffset = 24;

        private readonly long start;
        private uint frameCount;

        public IvfWriter(Stream stream, int width, int height, int fpsNumerator, int fpsDenominator = 1, string fourCC = "AV01")
            : base(stream, width, height, fpsNumerator, fpsDenominator)
        {
            if (fourCC.Length != 4 || !Ascii.IsValid(fourCC))
            {
                throw new ArgumentException("FourCC has to consist of four ASCII characters", nameof(fourCC));
            }

            start = stream.Position;

            Span<byte> header = stackalloc byte[HeaderSize];
            header.Clear();
            Encoding.ASCII.GetBytes("DKIF", header);
            BinaryPrimitives.WriteUInt16LittleEndian(header[6..], HeaderSize);
            Encoding.ASCII.GetBytes(fourCC, header[8..]);
            BinaryPrimitives.WriteUInt16LittleEndian(header[12..], Width);
            BinaryPrimitives.WriteUInt16LittleEndian(header[14..], Height);
            BinaryPrimitives.WriteUInt32LittleEndian(header[16..], FpsNumerator);
            BinaryPrimitives.WriteUInt32LittleEndian(header[20..], FpsDenominator);
            stream.Write(header);
        }

        protected override void AppendFrame(long timestamp, ReadOnlySpan<byte> data)
        {
            Span<byte> header = stackalloc byte[FrameHeaderSize];
            BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
            BinaryPrimitives.WriteInt64LittleEndian(header[4..], timestamp);
            Stream.Write(header);
            Stream.Write(data);
            frameCount++;
        }

        protected override void Complete()
        {
            Span<byte> count = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(count, frameCount);

            var end = Stream.Position;
            Stream.Position = start + FrameCountOffset;
            Stream.Write(count);
            Stream.Position = end;
        }
    }
}
