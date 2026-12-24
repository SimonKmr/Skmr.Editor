using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Skmr.Editor.Engine.Containers.Mkv
{
    internal readonly record struct EbmlElement(ElementId Id, long DataStart, long End, bool HasUnknownSize)
    {
        public long Size => End - DataStart;
    }

    internal class EbmlReader(Stream stream)
    {
        public long Position
        {
            get => stream.Position;
            set => stream.Position = value;
        }

        public long Length => stream.Length;

        /// <summary>
        /// Reads ID and size. Elements with unknown size reach to the end of the parent.
        /// </summary>
        public EbmlElement ReadElement(long parentEnd)
        {
            var id = ReadVint(keepMarker: true, out var idLength);
            if (idLength > 4) throw new InvalidDataException("Invalid EBML element ID");

            var size = ReadVint(keepMarker: false, out var sizeLength);
            var isUnknown = size == (1UL << (7 * sizeLength)) - 1;

            var dataStart = Position;
            if (dataStart > parentEnd || (!isUnknown && size > (ulong)(parentEnd - dataStart)))
            {
                throw new InvalidDataException($"EBML element 0x{id:X} is larger than its parent");
            }

            var end = isUnknown ? parentEnd : dataStart + (long)size;
            return new EbmlElement((ElementId)id, dataStart, end, isUnknown);
        }

        public IEnumerable<EbmlElement> ReadChildren(EbmlElement parent)
        {
            Position = parent.DataStart;
            while (Position < parent.End)
            {
                var child = ReadElement(parent.End);
                yield return child;
                Position = child.End;
            }
        }

        public ulong ReadVint(bool keepMarker, out int length)
        {
            var first = ReadByte();
            length = BitOperations.LeadingZeroCount((uint)first) - 24 + 1;
            if (length > 8) throw new InvalidDataException("Invalid EBML number");

            ulong result = keepMarker ? first : (ulong)(first & (0xFF >> length));
            for (int i = 1; i < length; i++)
            {
                result = result << 8 | ReadByte();
            }
            return result;
        }

        public byte ReadByte()
        {
            var value = stream.ReadByte();
            if (value < 0) throw new EndOfStreamException("Unexpected end of file");
            return (byte)value;
        }

        public byte[] ReadBytes(long count)
        {
            if (count < 0 || count > Length - Position)
            {
                throw new EndOfStreamException("Unexpected end of file");
            }

            var result = new byte[count];
            stream.ReadExactly(result);
            return result;
        }

        public byte[] ReadBinary(EbmlElement element) => ReadBytes(element.Size);

        public ulong ReadUInt(EbmlElement element)
        {
            if (element.Size > 8) throw new InvalidDataException("Invalid EBML integer");

            ulong result = 0;
            for (long i = 0; i < element.Size; i++)
            {
                result = result << 8 | ReadByte();
            }
            return result;
        }

        public double ReadFloat(EbmlElement element)
        {
            return element.Size switch
            {
                0 => 0,
                4 => BinaryPrimitives.ReadSingleBigEndian(ReadBinary(element)),
                8 => BinaryPrimitives.ReadDoubleBigEndian(ReadBinary(element)),
                _ => throw new InvalidDataException("Invalid EBML float"),
            };
        }

        public string ReadText(EbmlElement element) => Encoding.UTF8.GetString(ReadBinary(element)).TrimEnd('\0');
    }
}
