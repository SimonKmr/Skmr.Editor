namespace Skmr.Editor.Engine.Bitstreams
{
    internal ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> data = data;
        private int position;

        public readonly int Position => position;
        public readonly int Remaining => data.Length * 8 - position;

        public void AlignToByte() => position = (position + 7) / 8 * 8;

        public void Skip(int count)
        {
            if (count > Remaining) throw new InvalidDataException("Unexpected end of the bitstream");
            position += count;
        }

        public bool ReadFlag() => ReadBits(1) == 1;

        public uint ReadBits(int count)
        {
            uint result = 0;
            for (int i = 0; i < count; i++)
            {
                if (position >= data.Length * 8)
                {
                    throw new InvalidDataException("Unexpected end of the bitstream");
                }

                var bit = (data[position / 8] >> (7 - position % 8)) & 1;
                result = (result << 1) | (uint)bit;
                position++;
            }
            return result;
        }

        // ue(v) in H.264, uvlc() in AV1
        public uint ReadExpGolomb()
        {
            int leadingZeros = 0;
            while (!ReadFlag()) leadingZeros++;
            return leadingZeros < 32 ? ReadBits(leadingZeros) + (1u << leadingZeros) - 1 : uint.MaxValue;
        }
    }
}
