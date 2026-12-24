using System.Buffers.Binary;
using System.Text;

namespace Skmr.Editor.Engine.Containers.Mkv
{
    /// <summary>
    /// Builds nested EBML elements in memory.
    /// </summary>
    internal class EbmlBuilder
    {
        private readonly MemoryStream stream = new();

        public long Length => stream.Length;

        public byte[] ToArray() => stream.ToArray();

        public EbmlBuilder Master(ElementId id, Action<EbmlBuilder> content)
        {
            var child = new EbmlBuilder();
            content(child);
            return Binary(id, child.stream.GetBuffer().AsSpan(0, (int)child.Length));
        }

        public EbmlBuilder UInt(ElementId id, ulong value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(buffer, value);

            var start = 0;
            while (start < 7 && buffer[start] == 0) start++;
            return Binary(id, buffer[start..]);
        }

        /// <summary>
        /// Always uses eight bytes, so that the value can be replaced later.
        /// </summary>
        public EbmlBuilder FixedUInt(ElementId id, ulong value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(buffer, value);
            return Binary(id, buffer);
        }

        public EbmlBuilder Float(ElementId id, double value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteDoubleBigEndian(buffer, value);
            return Binary(id, buffer);
        }

        public EbmlBuilder Text(ElementId id, string value) => Binary(id, Encoding.UTF8.GetBytes(value));

        public EbmlBuilder Binary(ElementId id, ReadOnlySpan<byte> data)
        {
            Id(id);
            Size(data.Length);
            stream.Write(data);
            return this;
        }

        public EbmlBuilder Id(ElementId id)
        {
            stream.Write(GetIdBytes(id));
            return this;
        }

        public static byte[] GetIdBytes(ElementId id)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)id);

            var start = 0;
            while (buffer[start] == 0) start++;
            return buffer[start..].ToArray();
        }

        private void Size(long size)
        {
            // All bits set is reserved for an unknown size
            var length = 1;
            while (size >= (1L << (7 * length)) - 1) length++;

            var value = size | 1L << (7 * length);
            for (int i = length - 1; i >= 0; i--)
            {
                stream.WriteByte((byte)(value >> (8 * i)));
            }
        }
    }
}
