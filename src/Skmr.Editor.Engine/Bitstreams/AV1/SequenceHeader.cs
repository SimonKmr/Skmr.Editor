namespace Skmr.Editor.Engine.Bitstreams.AV1
{
    /// <summary>
    /// The values of the sequence header that containers have to repeat in their own headers.
    /// </summary>
    public class SequenceHeader
    {
        private const int SelectScreenContentTools = 2;

        public byte Profile { get; private set; }
        public byte Level { get; private set; }
        public bool HighTier { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public bool HighBitdepth { get; private set; }
        public bool TwelveBit { get; private set; }
        public bool Monochrome { get; private set; }
        public bool SubsamplingX { get; private set; }
        public bool SubsamplingY { get; private set; }
        public byte ChromaSamplePosition { get; private set; }

        /// <param name="payload">Payload of the sequence header OBU, without the OBU header</param>
        public SequenceHeader(ReadOnlySpan<byte> payload)
        {
            // Follows sequence_header_obu() in section 5.5 of the AV1 specification
            var reader = new BitReader(payload);

            Profile = (byte)reader.ReadBits(3);
            reader.ReadFlag(); // still_picture
            var reducedStillPictureHeader = reader.ReadFlag();

            if (reducedStillPictureHeader)
            {
                Level = (byte)reader.ReadBits(5);
            }
            else
            {
                ReadOperatingPoints(ref reader);
            }

            var widthBits = (int)reader.ReadBits(4) + 1;
            var heightBits = (int)reader.ReadBits(4) + 1;
            Width = (int)reader.ReadBits(widthBits) + 1;
            Height = (int)reader.ReadBits(heightBits) + 1;

            if (!reducedStillPictureHeader && reader.ReadFlag()) // frame_id_numbers_present_flag
            {
                reader.ReadBits(4 + 3);
            }

            reader.ReadBits(3); // superblock size, filter intra, intra edge filter

            if (!reducedStillPictureHeader)
            {
                ReadInterTools(ref reader);
            }

            reader.ReadBits(3); // superres, cdef, restoration

            ReadColorConfig(ref reader);
        }

        private void ReadOperatingPoints(ref BitReader reader)
        {
            var decoderModelInfoPresent = false;
            var bufferDelayBits = 0;

            if (reader.ReadFlag()) // timing_info_present_flag
            {
                reader.ReadBits(32); // num_units_in_display_tick
                reader.ReadBits(32); // time_scale
                if (reader.ReadFlag()) reader.ReadExpGolomb(); // equal_picture_interval

                decoderModelInfoPresent = reader.ReadFlag();
                if (decoderModelInfoPresent)
                {
                    bufferDelayBits = (int)reader.ReadBits(5) + 1;
                    reader.ReadBits(32); // num_units_in_decoding_tick
                    reader.ReadBits(5 + 5); // buffer_removal_time_length, frame_presentation_time_length
                }
            }

            var initialDisplayDelayPresent = reader.ReadFlag();
            var operatingPoints = reader.ReadBits(5) + 1;

            for (int i = 0; i < operatingPoints; i++)
            {
                reader.ReadBits(12); // operating_point_idc
                var level = (byte)reader.ReadBits(5);
                var highTier = level > 7 && reader.ReadFlag();

                if (i == 0)
                {
                    Level = level;
                    HighTier = highTier;
                }

                if (decoderModelInfoPresent && reader.ReadFlag())
                {
                    reader.ReadBits(bufferDelayBits); // decoder_buffer_delay
                    reader.ReadBits(bufferDelayBits); // encoder_buffer_delay
                    reader.ReadFlag(); // low_delay_mode_flag
                }

                if (initialDisplayDelayPresent && reader.ReadFlag())
                {
                    reader.ReadBits(4);
                }
            }
        }

        private static void ReadInterTools(ref BitReader reader)
        {
            reader.ReadBits(4); // interintra, masked, warped motion, dual filter

            var enableOrderHint = reader.ReadFlag();
            if (enableOrderHint)
            {
                reader.ReadBits(2); // jnt comp, ref frame mvs
            }

            // seq_choose_screen_content_tools
            var screenContentTools = reader.ReadFlag() ? SelectScreenContentTools : reader.ReadBits(1);
            if (screenContentTools > 0 && !reader.ReadFlag()) // seq_choose_integer_mv
            {
                reader.ReadFlag();
            }

            if (enableOrderHint)
            {
                reader.ReadBits(3);
            }
        }

        private void ReadColorConfig(ref BitReader reader)
        {
            HighBitdepth = reader.ReadFlag();
            TwelveBit = Profile == 2 && HighBitdepth && reader.ReadFlag();
            Monochrome = Profile != 1 && reader.ReadFlag();

            var isSrgb = false;
            if (reader.ReadFlag()) // color_description_present_flag
            {
                var primaries = reader.ReadBits(8);
                var transfer = reader.ReadBits(8);
                var matrix = reader.ReadBits(8);
                isSrgb = primaries == 1 && transfer == 13 && matrix == 0;
            }

            if (Monochrome)
            {
                SubsamplingX = true;
                SubsamplingY = true;
                return;
            }

            // sRGB is always stored without subsampling
            if (isSrgb) return;

            reader.ReadFlag(); // color_range

            if (Profile == 0)
            {
                SubsamplingX = true;
                SubsamplingY = true;
            }
            else if (Profile == 2)
            {
                SubsamplingX = !TwelveBit || reader.ReadFlag();
                SubsamplingY = TwelveBit && SubsamplingX && reader.ReadFlag();
            }

            if (SubsamplingX && SubsamplingY)
            {
                ChromaSamplePosition = (byte)reader.ReadBits(2);
            }
        }
    }
}
