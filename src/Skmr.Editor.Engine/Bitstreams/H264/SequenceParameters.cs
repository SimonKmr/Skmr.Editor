namespace Skmr.Editor.Engine.Bitstreams.H264
{
    /// <summary>
    /// The values of the sequence parameter set that containers have to repeat in their own headers,
    /// and on request also the ones that are needed to decode and display the video.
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

        /// <summary>Visible size, only available with <c>readPicture</c></summary>
        public int Width { get; }
        public int Height { get; }
        public bool IsInterlaced { get; }
        public bool IsFullRange { get; }

        /// <summary>ITU-T H.273, null if the video does not contain it</summary>
        public int? MatrixCoefficients { get; }

        /// <param name="unit">Complete unit with its header byte</param>
        /// <param name="readPicture">Also reads size and colors</param>
        public SequenceParameters(ReadOnlySpan<byte> unit, bool readPicture = false)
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
            if (!readPicture) return;

            if (HasChromaFormat)
            {
                reader.ReadFlag(); // qpprime_y_zero_transform_bypass_flag
                if (reader.ReadFlag()) SkipScalingLists(ref reader);
            }
            SkipPictureOrder(ref reader);

            var width = ((long)reader.ReadExpGolomb() + 1) * 16;
            var mapUnits = (long)reader.ReadExpGolomb() + 1;
            IsInterlaced = !reader.ReadFlag();
            if (IsInterlaced) reader.ReadFlag(); // mb_adaptive_frame_field_flag
            var height = mapUnits * 16 * (IsInterlaced ? 2 : 1);
            reader.ReadFlag(); // direct_8x8_inference_flag

            if (reader.ReadFlag())
            {
                var unitX = ChromaFormat is 1 or 2 ? 2 : 1;
                var unitY = (ChromaFormat == 1 ? 2 : 1) * (IsInterlaced ? 2 : 1);
                width -= ((long)reader.ReadExpGolomb() + reader.ReadExpGolomb()) * unitX;
                height -= ((long)reader.ReadExpGolomb() + reader.ReadExpGolomb()) * unitY;
            }

            if (width is <= 0 or > 16384 || height is <= 0 or > 16384)
            {
                throw new InvalidDataException("Invalid size of the H.264 video");
            }
            Width = (int)width;
            Height = (int)height;

            if (!reader.ReadFlag()) return; // vui_parameters_present_flag

            const uint extendedAspectRatio = 255;
            if (reader.ReadFlag() && reader.ReadBits(8) == extendedAspectRatio) reader.Skip(32);
            if (reader.ReadFlag()) reader.ReadFlag(); // overscan
            if (!reader.ReadFlag()) return; // video_signal_type_present_flag

            reader.ReadBits(3); // video_format
            IsFullRange = reader.ReadFlag();
            if (!reader.ReadFlag()) return; // colour_description_present_flag

            reader.Skip(16); // colour_primaries, transfer_characteristics
            MatrixCoefficients = (int)reader.ReadBits(8);
        }

        private void SkipScalingLists(ref BitReader reader)
        {
            for (int i = 0; i < (ChromaFormat == 3 ? 12 : 8); i++)
            {
                if (!reader.ReadFlag()) continue;

                int last = 8, next = 8;
                for (int j = 0; j < (i < 6 ? 16 : 64); j++)
                {
                    if (next != 0) next = (last + ReadSignedExpGolomb(ref reader)) & 0xFF;
                    if (next != 0) last = next;
                }
            }
        }

        private static void SkipPictureOrder(ref BitReader reader)
        {
            reader.ReadExpGolomb(); // log2_max_frame_num_minus4
            var type = reader.ReadExpGolomb();
            if (type == 0)
            {
                reader.ReadExpGolomb(); // log2_max_pic_order_cnt_lsb_minus4
            }
            else if (type == 1)
            {
                reader.ReadFlag(); // delta_pic_order_always_zero_flag
                reader.ReadExpGolomb(); // offset_for_non_ref_pic
                reader.ReadExpGolomb(); // offset_for_top_to_bottom_field
                var count = reader.ReadExpGolomb();
                for (int i = 0; i < count; i++) reader.ReadExpGolomb();
            }
            reader.ReadExpGolomb(); // max_num_ref_frames
            reader.ReadFlag(); // gaps_in_frame_num_value_allowed_flag
        }

        private static int ReadSignedExpGolomb(ref BitReader reader)
        {
            var value = reader.ReadExpGolomb();
            return (int)((value & 1) == 1 ? value / 2 + 1 : -(value / 2));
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
