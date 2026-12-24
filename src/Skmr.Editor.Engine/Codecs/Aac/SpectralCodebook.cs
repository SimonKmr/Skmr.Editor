namespace Skmr.Editor.Engine.Codecs.Aac
{
    /// <summary>
    /// Properties of the Huffman codebooks 1 to 11, which code two or four coefficients at once.
    /// </summary>
    internal class SpectralCodebook
    {
        public const int Zero = 0;
        public const int Escape = 11;
        public const int Noise = 13;
        public const int IntensityOutOfPhase = 14;
        public const int IntensityInPhase = 15;

        /// <summary>From this value on codebook 11 appends the exact value</summary>
        public const int EscapeValue = 16;
        public const int MaxEscapedValue = 8191;

        private static readonly SpectralCodebook[] codebooks =
        [
            new(1, 4, 1, true), new(2, 4, 1, true), new(3, 4, 2, false), new(4, 4, 2, false),
            new(5, 2, 4, true), new(6, 2, 4, true), new(7, 2, 7, false), new(8, 2, 7, false),
            new(9, 2, 12, false), new(10, 2, 12, false), new(11, 2, EscapeValue, false),
        ];

        public int Number { get; }

        /// <summary>Coefficients per code</summary>
        public int Dimension { get; }

        /// <summary>Largest absolute value without escape</summary>
        public int MaxValue { get; }

        /// <summary>If false, a sign bit follows for every coefficient that is not zero</summary>
        public bool IsSigned { get; }

        /// <summary>Number of different values per coefficient</summary>
        public int Base { get; }

        public ushort[] Codes => AacTables.SpectralCodes[Number - 1];
        public byte[] Lengths => AacTables.SpectralLengths[Number - 1];

        private SpectralCodebook(int number, int dimension, int maxValue, bool isSigned)
        {
            Number = number;
            Dimension = dimension;
            MaxValue = maxValue;
            IsSigned = isSigned;
            Base = isSigned ? 2 * maxValue + 1 : maxValue + 1;
        }

        public static SpectralCodebook Get(int number) => codebooks[number - 1];
    }
}
