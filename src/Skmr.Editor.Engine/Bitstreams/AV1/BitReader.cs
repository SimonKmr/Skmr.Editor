namespace Skmr.Editor.Engine.Bitstreams.AV1
{
    internal ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> data = data;
        private int position;

        public bool ReadFlag() => ReadBits(1) == 1;

        public uint ReadBits(int count)
        {
            uint result = 0;
            for (int i = 0; i < count; i++)
            {
                if (position >= data.Length * 8)
                {
                    throw new InvalidDataException("Unexpected end of AV1 header");
                }

                var bit = (data[position / 8] >> (7 - position % 8)) & 1;
                result = (result << 1) | (uint)bit;
                position++;
            }
            return result;
        }

        // uvlc() in the AV1 specification
        public void SkipUvlc()
        {
            int leadingZeros = 0;
            while (!ReadFlag()) leadingZeros++;
            if (leadingZeros < 32) ReadBits(leadingZeros);
        }
    }
}
