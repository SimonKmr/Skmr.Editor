using System.Buffers.Binary;
using System.Text;

namespace Skmr.Editor.Engine.Containers.Wav
{
    /// <summary>How the samples of a WAV file are stored</summary>
    public enum WavSampleFormat { Integer, Float }

    /// <summary>
    /// Reads the uncompressed samples of a WAV file. Files of more than 4 GB (RF64) and files whose recording was interrupted work as well.
    /// </summary>
    public sealed class WavReader : IDisposable
    {
        //https://www.mmsp.ece.mcgill.ca/Documents/AudioFormats/WAVE/WAVE.html
        private const ushort Pcm = 1;
        private const ushort IeeeFloat = 3;
        private const ushort Extensible = 0xFFFE;
        private const int MinimumFormatSize = 16;
        private const int SubFormatOffset = 24;

        private readonly FileStream stream;
        private readonly long dataStart;

        public int SampleRate { get; }
        public int Channels { get; }
        public int BitsPerSample { get; }
        public WavSampleFormat SampleFormat { get; }

        /// <summary>Samples per channel</summary>
        public long Length { get; }

        private int BytesPerFrame => Channels * BitsPerSample / 8;

        /// <exception cref="NotSupportedException">The samples are compressed</exception>
        /// <exception cref="InvalidDataException">It is not a WAV file, or it is damaged</exception>
        public WavReader(string path)
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try
            {
                var header = Read(0, 12);
                if (GetName(header) is not ("RIFF" or "RF64") || GetName(header.AsSpan(8)) != "WAVE") throw new InvalidDataException("The file is not a WAV file");

                byte[]? format = null;
                long? largeSize = null;
                var position = 12L;
                while (true)
                {
                    if (position + 8 > stream.Length) throw new InvalidDataException("The file does not contain any samples");
                    var chunk = Read(position, 8);
                    var name = GetName(chunk);
                    long size = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4));
                    position += 8;

                    if (name == "data")
                    {
                        dataStart = position;
                        // Only files of 4 GB and more use the other size. Without a size the recording was not completed.
                        if (size == uint.MaxValue && largeSize is long large) size = large;
                        var available = stream.Length - position;
                        if (size == 0 || size > available) size = available;
                        if (format is null) throw new InvalidDataException("The format of the samples is missing");

                        (SampleFormat, Channels, SampleRate, BitsPerSample) = ReadFormat(format);
                        Length = size / BytesPerFrame;
                        return;
                    }

                    if (name == "fmt ") format = Read(position, (int)Math.Clamp(size, MinimumFormatSize, 64));
                    else if (name == "ds64") largeSize = BinaryPrimitives.ReadInt64LittleEndian(Read(position, 16).AsSpan(8));
                    // Chunks always begin at an even position
                    position += size + size % 2;
                }
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        private static (WavSampleFormat, int, int, int) ReadFormat(byte[] format)
        {
            var type = BinaryPrimitives.ReadUInt16LittleEndian(format);
            var channels = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(2));
            var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(4));
            var bits = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(14));
            if (type == Extensible && format.Length >= SubFormatOffset + 2) type = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(SubFormatOffset));

            var sampleFormat = (type, bits) switch
            {
                (Pcm, 8 or 16 or 24 or 32) => WavSampleFormat.Integer,
                (IeeeFloat, 32 or 64) => WavSampleFormat.Float,
                _ => throw new NotSupportedException($"The WAV file uses the format {type} with {bits} bits, only uncompressed samples are supported"),
            };
            if (channels == 0 || sampleRate is 0 or > 1_000_000) throw new InvalidDataException("The format of the samples is damaged");
            return (sampleFormat, channels, (int)sampleRate, bits);
        }

        /// <summary>Reads samples as they are stored, fewer at the end of the file.</summary>
        /// <param name="position">In samples per channel</param>
        /// <param name="count">In samples per channel</param>
        public byte[] ReadSamples(long position, int count)
        {
            count = (int)Math.Clamp(Length - position, 0, count);
            return count == 0 ? [] : Read(dataStart + position * BytesPerFrame, count * BytesPerFrame);
        }

        private byte[] Read(long position, int count)
        {
            var result = new byte[count];
            stream.Position = position;
            stream.ReadExactly(result);
            return result;
        }

        private static string GetName(ReadOnlySpan<byte> data) => Encoding.ASCII.GetString(data[..4]);

        public void Dispose() => stream.Dispose();
    }
}
