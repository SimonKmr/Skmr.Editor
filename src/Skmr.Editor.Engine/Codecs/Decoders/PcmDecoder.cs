using Skmr.Editor.Engine.Containers.Wav;
using System.Buffers.Binary;

namespace Skmr.Editor.Engine.Codecs.Decoders
{
    /// <summary>Converts uncompressed samples as they are stored in WAV files.</summary>
    /// <param name="frameSize">Samples per channel in each result, shorter frames are completed with silence</param>
    public sealed class PcmDecoder(int sampleRate, int channels, int bitsPerSample, WavSampleFormat format, int frameSize) : IAudioDecoder
    {
        public int SampleRate => sampleRate;
        public int Channels => channels;

        public bool TryDecode(byte[] frame, out float[]? samples)
        {
            samples = new float[frameSize * channels];
            var size = bitsPerSample / 8;
            var count = Math.Min(samples.Length, frame.Length / size);
            for (int i = 0; i < count; i++)
            {
                var data = frame.AsSpan(i * size, size);
                samples[i] = (format, size) switch
                {
                    // The only one without a sign
                    (WavSampleFormat.Integer, 1) => (data[0] - 128) / 128f,
                    (WavSampleFormat.Integer, 2) => BinaryPrimitives.ReadInt16LittleEndian(data) / 32768f,
                    (WavSampleFormat.Integer, 3) => (data[0] | data[1] << 8 | (sbyte)data[2] << 16) / 8388608f,
                    (WavSampleFormat.Integer, 4) => BinaryPrimitives.ReadInt32LittleEndian(data) / 2147483648f,
                    (WavSampleFormat.Float, 4) => Clean(BinaryPrimitives.ReadSingleLittleEndian(data)),
                    _ => Clean((float)BinaryPrimitives.ReadDoubleLittleEndian(data)),
                };
            }
            return count > 0;
        }

        // A single invalid number would make everything silent that is mixed with it
        private static float Clean(float value) => float.IsFinite(value) ? value : 0;

        public void Dispose()
        {
        }
    }
}
