using System.Buffers.Binary;
using System.Text;

namespace Skmr.Editor.Engine.Containers.Mp4
{
    /// <summary>
    /// Builds nested atoms in memory. All numbers are big endian.
    /// </summary>
    internal class AtomBuilder
    {
        private readonly MemoryStream stream = new();

        public byte[] ToArray() => stream.ToArray();

        public AtomBuilder Atom(string type, Action<AtomBuilder> content)
        {
            var start = stream.Position;
            UInt32(0).Text(type);
            content(this);

            var end = stream.Position;
            stream.Position = start;
            UInt32(checked((uint)(end - start)));
            stream.Position = end;
            return this;
        }

        public AtomBuilder FullAtom(string type, byte version, uint flags, Action<AtomBuilder> content)
        {
            return Atom(type, x =>
            {
                x.UInt32((uint)version << 24 | flags);
                content(x);
            });
        }

        public AtomBuilder Bytes(ReadOnlySpan<byte> data)
        {
            stream.Write(data);
            return this;
        }

        public AtomBuilder Zeros(int count) => Bytes(new byte[count]);

        public AtomBuilder Text(string text) => Bytes(Encoding.ASCII.GetBytes(text));

        public AtomBuilder Byte(int value)
        {
            stream.WriteByte((byte)value);
            return this;
        }

        public AtomBuilder UInt16(ushort value)
        {
            Span<byte> buffer = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
            return Bytes(buffer);
        }

        public AtomBuilder UInt32(uint value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
            return Bytes(buffer);
        }

        public AtomBuilder UInt64(ulong value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(buffer, value);
            return Bytes(buffer);
        }
    }
}
