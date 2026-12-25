using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Skmr.Editor.Engine.Containers.Wav
{
    /// <summary>
    /// Writes samples with 16 bits to a new WAV file. The sizes are added at the end, <see cref="WavReader"/> can also read the file without them.
    /// </summary>
    public sealed class WavWriter : IDisposable
    {
        private const int HeaderSize = 44;
        private const int FormatSize = 16;
        private const ushort Pcm = 1;
        private const int BytesPerSample = sizeof(short);

        private readonly FileStream stream;
        private readonly int sampleRate;
        private readonly int channels;

        /// <summary>Samples per channel that were written so far</summary>
        public long Length { get; private set; }

        /// <exception cref="IOException">The file already exists, or can not be created</exception>
        public WavWriter(string path, int sampleRate, int channels)
        {
            (this.sampleRate, this.channels) = (sampleRate, channels);
            stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            WriteHeader(0);
        }

        /// <param name="samples">Of all channels, one after the other</param>
        public void Write(ReadOnlySpan<short> samples)
        {
            if (BitConverter.IsLittleEndian) stream.Write(MemoryMarshal.AsBytes(samples));
            else
            {
                Span<byte> bytes = stackalloc byte[BytesPerSample];
                foreach (var sample in samples)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(bytes, sample);
                    stream.Write(bytes);
                }
            }
            Length += samples.Length / channels;
        }

        /// <summary>Removes everything that was written.</summary>
        public void Clear()
        {
            stream.SetLength(HeaderSize);
            stream.Position = HeaderSize;
            Length = 0;
        }

        private void WriteHeader(long dataSize)
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            var bytesPerFrame = channels * BytesPerSample;
            "RIFF"u8.CopyTo(header);
            BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)Math.Min(uint.MaxValue, dataSize + HeaderSize - 8));
            "WAVEfmt "u8.CopyTo(header[8..]);
            BinaryPrimitives.WriteInt32LittleEndian(header[16..], FormatSize);
            BinaryPrimitives.WriteUInt16LittleEndian(header[20..], Pcm);
            BinaryPrimitives.WriteUInt16LittleEndian(header[22..], (ushort)channels);
            BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
            BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * bytesPerFrame);
            BinaryPrimitives.WriteUInt16LittleEndian(header[32..], (ushort)bytesPerFrame);
            BinaryPrimitives.WriteUInt16LittleEndian(header[34..], BytesPerSample * 8);
            "data"u8.CopyTo(header[36..]);
            BinaryPrimitives.WriteUInt32LittleEndian(header[40..], (uint)Math.Min(uint.MaxValue, dataSize));
            stream.Position = 0;
            stream.Write(header);
        }

        public void Dispose()
        {
            try
            {
                if (stream.CanWrite) WriteHeader(Length * channels * BytesPerSample);
            }
            finally
            {
                stream.Dispose();
            }
        }
    }
}
