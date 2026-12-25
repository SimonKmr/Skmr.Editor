namespace Skmr.Editor.Engine.Bitstreams.H264
{
    /// <summary>
    /// The values of the sequence parameter set that containers have to repeat in their own headers.
    /// </summary>
    internal class SequenceParameters
    {
        private static readonly byte[] profilesWithChromaFormat = [100, 110, 122, 244, 44, 83, 86, 118, 128, 138, 139, 134, 135];

        public byte Profile { get; }
        public byte Compatibility { get; }
        public byte Level { get; }

        /// <summary>False for the baseline, main and extended profile, which always use 4:2:0 with 8 bits</summary>
        public bool HasChromaFormat => profilesWithChromaFormat.Contains(Profile);
        public int ChromaFormat { get; } = 1;
        public int LumaBitDepth { get; } = 8;
        public int ChromaBitDepth { get; } = 8;

        /// <param name="unit">Complete unit with its header byte</param>
        public SequenceParameters(ReadOnlySpan<byte> unit)
        {
            var reader = new BitReader(RemoveEmulationPrevention(unit[1..]));
            Profile = (byte)reader.ReadBits(8);
            Compatibility = (byte)reader.ReadBits(8);
            Level = (byte)reader.ReadBits(8);
            reader.ReadExpGolomb(); // seq_parameter_set_id
            if (HasChromaFormat)
            {
                ChromaFormat = (int)reader.ReadExpGolomb();
                if (ChromaFormat == 3) reader.ReadFlag(); // separate_colour_plane_flag
                LumaBitDepth = 8 + (int)reader.ReadExpGolomb();
                ChromaBitDepth = 8 + (int)reader.ReadExpGolomb();

                if (ChromaFormat > 3 || LumaBitDepth > 14 || ChromaBitDepth > 14)
                {
                    throw new InvalidDataException("Invalid H.264 sequence parameters");
                }
            }
        }

        // A 3 after two zeros is inserted, so that no start code can occur within the data
        private static byte[] RemoveEmulationPrevention(ReadOnlySpan<byte> data)
        {
            var result = new List<byte>(data.Length);
            var zeros = 0;
            foreach (var x in data)
            {
                if (zeros >= 2 && x == 3)
                {
                    zeros = 0;
                    continue;
                }
                zeros = x == 0 ? zeros + 1 : 0;
                result.Add(x);
            }
            return result.ToArray();
        }
    }
}
