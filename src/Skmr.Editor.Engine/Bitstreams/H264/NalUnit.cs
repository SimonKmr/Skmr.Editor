namespace Skmr.Editor.Engine.Bitstreams.H264
{
    /// <param name="Data">With the header byte, without start code or length</param>
    internal readonly record struct NalUnit(byte[] Data)
    {
        public const int InstantRefresh = 5;
        public const int SequenceParameters = 7;
        public const int PictureParameters = 8;
        public const int Delimiter = 9;

        public int Type => Data[0] & 0b11111;
        public bool IsPicture => Type is >= 1 and <= InstantRefresh;

        /// <summary>
        /// Splits data in which every unit starts with 00 00 01 (Annex B).
        /// </summary>
        public static List<NalUnit> SplitByStartCode(ReadOnlySpan<byte> data)
        {
            ReadOnlySpan<byte> startCode = [0, 0, 1];
            var result = new List<NalUnit>();

            var start = data.IndexOf(startCode);
            if (start < 0 || data[..start].ContainsAnyExcept((byte)0))
            {
                throw new InvalidDataException("The H.264 data does not begin with a start code");
            }

            while (start >= 0)
            {
                data = data[(start + startCode.Length)..];
                start = data.IndexOf(startCode);

                // Units never end with zeros, they belong to the next start code
                var unit = (start < 0 ? data : data[..start]).TrimEnd((byte)0);
                if (!unit.IsEmpty) result.Add(new NalUnit(unit.ToArray()));
            }
            return result;
        }

        /// <summary>
        /// Splits data in which every unit starts with its length, as in MP4 and Matroska.
        /// </summary>
        public static List<NalUnit> SplitByLength(ReadOnlySpan<byte> data, int lengthSize)
        {
            var result = new List<NalUnit>();
            while (!data.IsEmpty)
            {
                if (data.Length < lengthSize) throw new InvalidDataException("Invalid length of a H.264 unit");

                uint length = 0;
                foreach (var x in data[..lengthSize]) length = length << 8 | x;
                data = data[lengthSize..];

                if (length > data.Length) throw new InvalidDataException("Invalid length of a H.264 unit");
                if (length > 0) result.Add(new NalUnit(data[..(int)length].ToArray()));
                data = data[(int)length..];
            }
            return result;
        }
    }
}
