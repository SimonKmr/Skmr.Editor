namespace Skmr.Editor.Engine.Bitstreams
{
    internal class BitWriter
    {
        private readonly List<byte> bytes = new();
        private ulong buffer;
        private int buffered;

        public int Position => bytes.Count * 8 + buffered;

        /// <param name="count">At most 32 bits</param>
        public void Write(uint value, int count)
        {
            buffer = buffer << count | value;
            buffered += count;
            while (buffered >= 8)
            {
                buffered -= 8;
                bytes.Add((byte)(buffer >> buffered));
            }
            buffer &= (1UL << buffered) - 1;
        }

        public void Write(bool value) => Write(value ? 1u : 0u, 1);

        /// <summary>
        /// Fills the last byte with zeros.
        /// </summary>
        public byte[] ToArray()
        {
            if (buffered > 0) Write(0, 8 - buffered);
            return bytes.ToArray();
        }
    }
}
