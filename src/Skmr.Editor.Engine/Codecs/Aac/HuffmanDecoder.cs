using Skmr.Editor.Engine.Bitstreams;

namespace Skmr.Editor.Engine.Codecs.Aac
{
    internal class HuffmanDecoder
    {
        // Two entries per node: next node for bit 0 and bit 1. Negative values are inverted symbols.
        private readonly List<int> nodes = [0, 0];

        public HuffmanDecoder(IReadOnlyList<uint> codes, IReadOnlyList<byte> lengths)
        {
            for (int symbol = 0; symbol < codes.Count; symbol++)
            {
                var node = 0;
                for (int bit = lengths[symbol] - 1; bit >= 0; bit--)
                {
                    var index = node + (int)(codes[symbol] >> bit & 1);
                    if (bit == 0)
                    {
                        nodes[index] = ~symbol;
                        break;
                    }

                    if (nodes[index] == 0)
                    {
                        nodes[index] = nodes.Count;
                        nodes.AddRange([0, 0]);
                    }
                    node = nodes[index];
                }
            }
        }

        // The codes are complete, so every sequence of bits leads to a symbol
        public int Read(ref BitReader reader)
        {
            var node = 0;
            do
            {
                node = nodes[node + (int)reader.ReadBits(1)];
            } while (node > 0);
            return ~node;
        }
    }
}
