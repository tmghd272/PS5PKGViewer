// ATRAC9 decoder and wave writer from VGAudio (https://github.com/Thealexbarney/VGAudio), MIT License:
//   Copyright (c) 2016 Alex Barney. Permission is hereby granted, free of charge, to any person obtaining a copy of this
//   software and associated documentation files (the "Software"), to deal in the Software without restriction, including
//   without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the
//   Software. The above copyright notice and this permission notice shall be included in all copies or substantial portions
//   of the Software. THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND.
//
// Merged into a single file. Local change: Utilities/ArrayUnpacker.cs, Inflate() now reads the DeflateStream until the buffer
// is full. The NuGet build assumes one DeflateStream.Read returns everything, which is not true on .NET Core / .NET 5+ and
// made the ATRAC9 tables unpack wrongly ("The type initializer for 'VGAudio.Codecs.Atrac9.Tables' threw an exception").
#nullable disable
#pragma warning disable
// ===== Codecs/Atrac9/Atrac9Config.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using System.IO;
    using VGAudio.Utilities;
    /// <summary>
    /// Stores the configuration data needed to decode or encode an ATRAC9 stream.
    /// </summary>
    public class Atrac9Config
    {
        /// <summary>
        /// The 4-byte ATRAC9 configuration data.
        /// </summary>
        public byte[] ConfigData { get; }

        /// <summary>
        /// A 4-bit value specifying one of 16 sample rates.
        /// </summary>
        public int SampleRateIndex { get; }
        /// <summary>
        /// A 3-bit value specifying one of 6 substream channel mappings.
        /// </summary>
        public int ChannelConfigIndex { get; }
        /// <summary>
        /// An 11-bit value containing the average size of a single frame.
        /// </summary>
        public int FrameBytes { get; }
        /// <summary>
        /// A 2-bit value indicating how many frames are in each superframe.
        /// </summary>
        public int SuperframeIndex { get; }

        /// <summary>
        /// The channel mapping used by the ATRAC9 stream.
        /// </summary>
        public ChannelConfig ChannelConfig { get; }
        /// <summary>
        /// The total number of channels in the ATRAC9 stream.
        /// </summary>
        public int ChannelCount { get; }
        /// <summary>
        /// The sample rate of the ATRAC9 stream.
        /// </summary>
        public int SampleRate { get; }
        /// <summary>
        /// Indicates whether the ATRAC9 stream has a <see cref="SampleRateIndex"/> of 8 or above.
        /// </summary>
        public bool HighSampleRate { get; }

        /// <summary>
        /// The number of frames in each superframe.
        /// </summary>
        public int FramesPerSuperframe { get; }
        /// <summary>
        /// The number of samples in one frame as an exponent of 2.
        /// <see cref="FrameSamples"/> = 2^<see cref="FrameSamplesPower"/>.
        /// </summary>
        public int FrameSamplesPower { get; }
        /// <summary>
        /// The number of samples in one frame.
        /// </summary>
        public int FrameSamples { get; }
        /// <summary>
        /// The number of bytes in one superframe.
        /// </summary>
        public int SuperframeBytes { get; }
        /// <summary>
        /// The number of samples in one superframe.
        /// </summary>
        public int SuperframeSamples { get; }

        /// <summary>
        /// Reads ATRAC9 configuration data and calculates the stream parameters from it.
        /// </summary>
        /// <param name="configData">The processed ATRAC9 configuration.</param>
        public Atrac9Config(byte[] configData)
        {
            if (configData == null || configData.Length != 4)
            {
                throw new InvalidDataException("Config data must be 4 bytes long");
            }

            ReadConfigData(configData, out int a, out int b, out int c, out int d);
            SampleRateIndex = a;
            ChannelConfigIndex = b;
            FrameBytes = c;
            SuperframeIndex = d;
            ConfigData = configData;

            FramesPerSuperframe = 1 << SuperframeIndex;
            SuperframeBytes = FrameBytes << SuperframeIndex;
            ChannelConfig = Tables.ChannelConfig[ChannelConfigIndex];

            ChannelCount = ChannelConfig.ChannelCount;
            SampleRate = Tables.SampleRates[SampleRateIndex];
            HighSampleRate = SampleRateIndex > 7;
            FrameSamplesPower = Tables.SamplingRateIndexToFrameSamplesPower[SampleRateIndex];
            FrameSamples = 1 << FrameSamplesPower;
            SuperframeSamples = FrameSamples * FramesPerSuperframe;
        }

        private static void ReadConfigData(byte[] configData, out int sampleRateIndex, out int channelConfigIndex, out int frameBytes, out int superframeIndex)
        {
            var reader = new BitReader(configData);

            int header = reader.ReadInt(8);
            sampleRateIndex = reader.ReadInt(4);
            channelConfigIndex = reader.ReadInt(3);
            int validationBit = reader.ReadInt(1);
            frameBytes = reader.ReadInt(11) + 1;
            superframeIndex = reader.ReadInt(2);

            if (header != 0xFE || validationBit != 0)
            {
                throw new InvalidDataException("ATRAC9 Config Data is invalid");
            }
        }
    }
}

// ===== Codecs/Atrac9/Atrac9Decoder.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using System;
    using VGAudio.Utilities;
    /// <summary>
    /// Decodes an ATRAC9 stream into 16-bit PCM.
    /// </summary>
    public class Atrac9Decoder
    {
        public Atrac9Config Config { get; private set; }

        private Frame Frame { get; set; }
        private BitReader Reader { get; set; }
        private bool _initialized;

        /// <summary>
        /// Sets up the decoder to decode an ATRAC9 stream based on the information in <paramref name="configData"/>.
        /// </summary>
        /// <param name="configData">A 4-byte value containing information about the ATRAC9 stream.</param>
        public void Initialize(byte[] configData)
        {
            Config = new Atrac9Config(configData);
            Frame = new Frame(Config);
            Reader = new BitReader(null);
            _initialized = true;
        }

        /// <summary>
        /// Decodes one superframe of ATRAC9 data.
        /// </summary>
        /// <param name="atrac9Data">The ATRAC9 data to decode. The array must be at least
        /// <see cref="Config"/>.<see cref="Atrac9Config.SuperframeBytes"/> bytes long.</param>
        /// <param name="pcmOut">A buffer that the decoded PCM data will be placed in.
        /// The array must have dimensions of at least [<see cref="Config"/>.<see cref="Atrac9Config.ChannelCount"/>]
        /// [<see cref="Config"/>.<see cref="Atrac9Config.SuperframeSamples"/>].</param>
        public void Decode(byte[] atrac9Data, short[][] pcmOut)
        {
            if (!_initialized) throw new InvalidOperationException("Decoder must be initialized before decoding.");

            ValidateDecodeBuffers(atrac9Data, pcmOut);
            Reader.SetBuffer(atrac9Data);
            DecodeSuperFrame(pcmOut);
        }

        private void ValidateDecodeBuffers(byte[] atrac9Buffer, short[][] pcmBuffer)
        {
            if (atrac9Buffer == null) throw new ArgumentNullException(nameof(atrac9Buffer));
            if (pcmBuffer == null) throw new ArgumentNullException(nameof(pcmBuffer));

            if (atrac9Buffer.Length < Config.SuperframeBytes)
            {
                throw new ArgumentException("ATRAC9 buffer is too small");
            }

            if (pcmBuffer.Length < Config.ChannelCount)
            {
                throw new ArgumentException("PCM buffer is too small");
            }

            for (int i = 0; i < Config.ChannelCount; i++)
            {
                if (pcmBuffer[i]?.Length < Config.SuperframeSamples)
                {
                    throw new ArgumentException("PCM buffer is too small");
                }
            }
        }

        private void DecodeSuperFrame(short[][] pcmOut)
        {
            for (int i = 0; i < Config.FramesPerSuperframe; i++)
            {
                Frame.FrameIndex = i;
                DecodeFrame(Reader, Frame);
                PcmFloatToShort(pcmOut, i * Config.FrameSamples);
                Reader.AlignPosition(8);
            }
        }

        private void PcmFloatToShort(short[][] pcmOut, int start)
        {
            int endSample = start + Config.FrameSamples;
            int channelNum = 0;
            foreach (Block block in Frame.Blocks)
            {
                foreach (Channel channel in block.Channels)
                {
                    double[] pcmSrc = channel.Pcm;
                    short[] pcmDest = pcmOut[channelNum++];
                    for (int d = 0, s = start; s < endSample; d++, s++)
                    {
                        double sample = pcmSrc[d];
                        // Not using Math.Round because it's ~20x slower on 64-bit
                        int roundedSample = (int)Math.Floor(sample + 0.5);
                        pcmDest[s] = Helpers.Clamp16(roundedSample);
                    }
                }
            }
        }

        private static void DecodeFrame(BitReader reader, Frame frame)
        {
            Unpack.UnpackFrame(reader, frame);

            foreach (Block block in frame.Blocks)
            {
                Quantization.DequantizeSpectra(block);
                Stereo.ApplyIntensityStereo(block);
                Quantization.ScaleSpectrum(block);
                BandExtension.ApplyBandExtension(block);
                ImdctBlock(block);
            }
        }

        private static void ImdctBlock(Block block)
        {
            foreach (Channel channel in block.Channels)
            {
                channel.Mdct.RunImdct(channel.Spectra, channel.Pcm);
            }
        }
    }
}

// ===== Codecs/Atrac9/Atrac9Parameters.cs =====
namespace VGAudio.Codecs.Atrac9
{
    public class Atrac9Parameters : CodecParameters
    {
        public Atrac9Parameters() { }
        public Atrac9Parameters(CodecParameters source) : base(source) { }
    }
}

// ===== Codecs/Atrac9/Atrac9Rng.cs =====
namespace VGAudio.Codecs.Atrac9
{
    /// <summary>
    /// An Xorshift RNG used by the ATRAC9 codec
    /// </summary>
    internal class Atrac9Rng
    {
        private ushort _stateA;
        private ushort _stateB;
        private ushort _stateC;
        private ushort _stateD;

        public Atrac9Rng(ushort seed)
        {
            int startValue = 0x4D93 * (seed ^ (seed >> 14));

            _stateA = (ushort)(3 - startValue);
            _stateB = (ushort)(2 - startValue);
            _stateC = (ushort)(1 - startValue);
            _stateD = (ushort)(0 - startValue);
        }

        public ushort Next()
        {
            ushort t = (ushort)(_stateD ^ (_stateD << 5));
            _stateD = _stateC;
            _stateC = _stateB;
            _stateB = _stateA;
            _stateA = (ushort)(t ^ _stateA ^ ((t ^ (_stateA >> 5)) >> 4));
            return _stateA;
        }
    }
}

// ===== Codecs/Atrac9/BandExtension.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using System;
    using static VGAudio.Codecs.Atrac9.Tables;
    internal static class BandExtension
    {
        public static void ApplyBandExtension(Block block)
        {
            if (!block.BandExtensionEnabled || !block.HasExtensionData) return;

            foreach (Channel channel in block.Channels)
            {
                ApplyBandExtensionChannel(channel);
            }
        }

        private static void ApplyBandExtensionChannel(Channel channel)
        {
            int groupAUnit = channel.Block.QuantizationUnitCount;
            int[] scaleFactors = channel.ScaleFactors;
            double[] spectra = channel.Spectra;
            double[] scales = channel.BexScales;
            int[] values = channel.BexValues;

            GetBexBandInfo(out int bandCount, out int groupBUnit, out int groupCUnit, groupAUnit);
            int totalUnits = Math.Max(groupCUnit, 22);

            int groupABin = QuantUnitToCoeffIndex[groupAUnit];
            int groupBBin = QuantUnitToCoeffIndex[groupBUnit];
            int groupCBin = QuantUnitToCoeffIndex[groupCUnit];
            int totalBins = QuantUnitToCoeffIndex[totalUnits];

            FillHighFrequencies(spectra, groupABin, groupBBin, groupCBin, totalBins);

            switch (channel.BexMode)
            {
                case 0:
                    int bexQuantUnits = totalUnits - groupAUnit;

                    switch (bandCount)
                    {
                        case 3:
                            scales[0] = BexMode0Bands3[0][values[0]];
                            scales[1] = BexMode0Bands3[1][values[0]];
                            scales[2] = BexMode0Bands3[2][values[1]];
                            scales[3] = BexMode0Bands3[3][values[2]];
                            scales[4] = BexMode0Bands3[4][values[3]];
                            break;
                        case 4:
                            scales[0] = BexMode0Bands4[0][values[0]];
                            scales[1] = BexMode0Bands4[1][values[0]];
                            scales[2] = BexMode0Bands4[2][values[1]];
                            scales[3] = BexMode0Bands4[3][values[2]];
                            scales[4] = BexMode0Bands4[4][values[3]];
                            break;
                        case 5:
                            scales[0] = BexMode0Bands5[0][values[0]];
                            scales[1] = BexMode0Bands5[1][values[1]];
                            scales[2] = BexMode0Bands5[2][values[1]];
                            break;
                    }

                    scales[bexQuantUnits - 1] = SpectrumScale[scaleFactors[groupAUnit]];

                    AddNoiseToSpectrum(channel, QuantUnitToCoeffIndex[totalUnits - 1],
                        QuantUnitToCoeffCount[totalUnits - 1]);
                    ScaleBexQuantUnits(spectra, scales, groupAUnit, totalUnits);
                    break;
                case 1:
                    for (int i = groupAUnit; i < totalUnits; i++)
                    {
                        scales[i - groupAUnit] = SpectrumScale[scaleFactors[i]];
                    }

                    AddNoiseToSpectrum(channel, groupABin, totalBins - groupABin);
                    ScaleBexQuantUnits(spectra, scales, groupAUnit, totalUnits);
                    break;
                case 2:
                    double groupAScale2 = BexMode2Scale[values[0]];
                    double groupBScale2 = BexMode2Scale[values[1]];

                    for (int i = groupABin; i < groupBBin; i++)
                    {
                        spectra[i] *= groupAScale2;
                    }

                    for (int i = groupBBin; i < groupCBin; i++)
                    {
                        spectra[i] *= groupBScale2;
                    }
                    return;
                case 3:
                    double rate = Math.Pow(2, BexMode3Rate[values[1]]);
                    double scale = BexMode3Initial[values[0]];
                    for (int i = groupABin; i < totalBins; i++)
                    {
                        scale *= rate;
                        spectra[i] *= scale;
                    }
                    return;
                case 4:
                    double mult = BexMode4Multiplier[values[0]];
                    double groupAScale4 = 0.7079468 * mult;
                    double groupBScale4 = 0.5011902 * mult;
                    double groupCScale4 = 0.3548279 * mult;

                    for (int i = groupABin; i < groupBBin; i++)
                    {
                        spectra[i] *= groupAScale4;
                    }

                    for (int i = groupBBin; i < groupCBin; i++)
                    {
                        spectra[i] *= groupBScale4;
                    }

                    for (int i = groupCBin; i < totalBins; i++)
                    {
                        spectra[i] *= groupCScale4;
                    }
                    return;
            }
        }

        private static void ScaleBexQuantUnits(double[] spectra, double[] scales, int startUnit, int totalUnits)
        {
            for (int i = startUnit; i < totalUnits; i++)
            {
                for (int k = QuantUnitToCoeffIndex[i]; k < QuantUnitToCoeffIndex[i + 1]; k++)
                {
                    spectra[k] *= scales[i - startUnit];
                }
            }
        }

        private static void FillHighFrequencies(double[] spectra, int groupABin, int groupBBin, int groupCBin, int totalBins)
        {
            for (int i = 0; i < groupBBin - groupABin; i++)
            {
                spectra[groupABin + i] = spectra[groupABin - i - 1];
            }

            for (int i = 0; i < groupCBin - groupBBin; i++)
            {
                spectra[groupBBin + i] = spectra[groupBBin - i - 1];
            }

            for (int i = 0; i < totalBins - groupCBin; i++)
            {
                spectra[groupCBin + i] = spectra[groupCBin - i - 1];
            }
        }

        private static void AddNoiseToSpectrum(Channel channel, int index, int count)
        {
            if (channel.Rng == null)
            {
                int[] sf = channel.ScaleFactors;
                ushort seed = (ushort)(543 * (sf[8] + sf[12] + sf[15] + 1));
                channel.Rng = new Atrac9Rng(seed);
            }
            for (int i = 0; i < count; i++)
            {
                channel.Spectra[i + index] = channel.Rng.Next() / 65535.0 * 2.0 - 1.0;
            }
        }

        public static void GetBexBandInfo(out int bandCount, out int groupAUnit, out int groupBUnit, int quantUnits)
        {
            groupAUnit = BexGroupInfo[quantUnits - 13][0];
            groupBUnit = BexGroupInfo[quantUnits - 13][1];
            bandCount = BexGroupInfo[quantUnits - 13][2];
        }
    }
}

// ===== Codecs/Atrac9/BitAllocation.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using System;
    internal static class BitAllocation
    {
        public static void CreateGradient(Block block)
        {
            int valueCount = block.GradientEndValue - block.GradientStartValue;
            int unitCount = block.GradientEndUnit - block.GradientStartUnit;

            for (int i = 0; i < block.GradientEndUnit; i++)
            {
                block.Gradient[i] = block.GradientStartValue;
            }

            for (int i = block.GradientEndUnit; i <= block.QuantizationUnitCount; i++)
            {
                block.Gradient[i] = block.GradientEndValue;
            }
            if (unitCount <= 0) return;
            if (valueCount == 0) return;

            byte[] curve = Tables.GradientCurves[unitCount - 1];
            if (valueCount <= 0)
            {
                double scale = (-valueCount - 1) / 31.0;
                int baseVal = block.GradientStartValue - 1;
                for (int i = block.GradientStartUnit; i < block.GradientEndUnit; i++)
                {
                    block.Gradient[i] = baseVal - (int)(curve[i - block.GradientStartUnit] * scale);
                }
            }
            else
            {
                double scale = (valueCount - 1) / 31.0;
                int baseVal = block.GradientStartValue + 1;
                for (int i = block.GradientStartUnit; i < block.GradientEndUnit; i++)
                {
                    block.Gradient[i] = baseVal + (int)(curve[i - block.GradientStartUnit] * scale);
                }
            }
        }

        public static void CalculateMask(Channel channel)
        {
            Array.Clear(channel.PrecisionMask, 0, channel.PrecisionMask.Length);
            for (int i = 1; i < channel.Block.QuantizationUnitCount; i++)
            {
                int delta = channel.ScaleFactors[i] - channel.ScaleFactors[i - 1];
                if (delta > 1)
                {
                    channel.PrecisionMask[i] += Math.Min(delta - 1, 5);
                }
                else if (delta < -1)
                {
                    channel.PrecisionMask[i - 1] += Math.Min(delta * -1 - 1, 5);
                }
            }
        }

        public static void CalculatePrecisions(Channel channel)
        {
            Block block = channel.Block;

            if (block.GradientMode != 0)
            {
                for (int i = 0; i < block.QuantizationUnitCount; i++)
                {
                    channel.Precisions[i] = channel.ScaleFactors[i] + channel.PrecisionMask[i] - block.Gradient[i];
                    if (channel.Precisions[i] > 0)
                    {
                        switch (block.GradientMode)
                        {
                            case 1:
                                channel.Precisions[i] /= 2;
                                break;
                            case 2:
                                channel.Precisions[i] = 3 * channel.Precisions[i] / 8;
                                break;
                            case 3:
                                channel.Precisions[i] /= 4;
                                break;
                        }
                    }
                }
            }
            else
            {
                for (int i = 0; i < block.QuantizationUnitCount; i++)
                {
                    channel.Precisions[i] = channel.ScaleFactors[i] - block.Gradient[i];
                }
            }

            for (int i = 0; i < block.QuantizationUnitCount; i++)
            {
                if (channel.Precisions[i] < 1)
                {
                    channel.Precisions[i] = 1;
                }
            }

            for (int i = 0; i < block.GradientBoundary; i++)
            {
                channel.Precisions[i]++;
            }

            for (int i = 0; i < block.QuantizationUnitCount; i++)
            {
                channel.PrecisionsFine[i] = 0;
                if (channel.Precisions[i] > 15)
                {
                    channel.PrecisionsFine[i] = channel.Precisions[i] - 15;
                    channel.Precisions[i] = 15;
                }
            }
        }

        public static byte[][] GenerateGradientCurves()
        {
            byte[] main =
            {
                01, 01, 01, 01, 02, 02, 02, 02, 03, 03, 03, 04, 04, 05, 05, 06, 07, 08, 09, 10, 11, 12, 13, 15,
                16, 18, 19, 20, 21, 22, 23, 24, 25, 26, 26, 27, 27, 28, 28, 28, 29, 29, 29, 29, 30, 30, 30, 30
            };
            var curves = new byte[main.Length][];

            for (int length = 1; length <= main.Length; length++)
            {
                curves[length - 1] = new byte[length];
                for (int i = 0; i < length; i++)
                {
                    curves[length - 1][i] = main[i * main.Length / length];
                }
            }
            return curves;
        }
    }
}

// ===== Codecs/Atrac9/Block.cs =====
namespace VGAudio.Codecs.Atrac9
{
    internal class Block
    {
        public Atrac9Config Config { get; }
        public BlockType BlockType { get; }
        public int BlockIndex { get; }
        public Frame Frame { get; }

        public Channel[] Channels { get; }
        public int ChannelCount { get; }

        public bool FirstInSuperframe { get; set; }
        public bool ReuseBandParams { get; set; }

        public int BandCount { get; set; }
        public int StereoBand { get; set; }
        public int ExtensionBand { get; set; }
        public int QuantizationUnitCount { get; set; }
        public int StereoQuantizationUnit { get; set; }
        public int ExtensionUnit { get; set; }
        public int QuantizationUnitsPrev { get; set; }

        public int[] Gradient { get; } = new int[31];
        public int GradientMode { get; set; }
        public int GradientStartUnit { get; set; }
        public int GradientStartValue { get; set; }
        public int GradientEndUnit { get; set; }
        public int GradientEndValue { get; set; }
        public int GradientBoundary { get; set; }

        public int PrimaryChannelIndex { get; set; }
        public int[] JointStereoSigns { get; } = new int[30];
        public bool HasJointStereoSigns { get; set; }
        public Channel PrimaryChannel => Channels[PrimaryChannelIndex == 0 ? 0 : 1];
        public Channel SecondaryChannel => Channels[PrimaryChannelIndex == 0 ? 1 : 0];

        public bool BandExtensionEnabled { get; set; }
        public bool HasExtensionData { get; set; }
        public int BexDataLength { get; set; }
        public int BexMode { get; set; }

        public Block(Frame parentFrame, int blockIndex)
        {
            Frame = parentFrame;
            BlockIndex = blockIndex;
            Config = parentFrame.Config;
            BlockType = Config.ChannelConfig.BlockTypes[blockIndex];
            ChannelCount = BlockTypeToChannelCount(BlockType);
            Channels = new Channel[ChannelCount];
            for (int i = 0; i < ChannelCount; i++)
            {
                Channels[i] = new Channel(this, i);
            }
        }

        public static int BlockTypeToChannelCount(BlockType blockType)
        {
            switch (blockType)
            {
                case BlockType.Mono:
                    return 1;
                case BlockType.Stereo:
                    return 2;
                case BlockType.LFE:
                    return 1;
                default:
                    return 0;
            }
        }
    }

    public enum BlockType
    {
        Mono = 0,
        Stereo = 1,
        LFE = 2
    }
}

// ===== Codecs/Atrac9/Channel.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using VGAudio.Utilities;
    internal class Channel
    {
        public Atrac9Config Config { get; }
        public int ChannelIndex { get; }
        public bool IsPrimary => Block.PrimaryChannelIndex == ChannelIndex;
        public Block Block { get; }
        public Mdct Mdct { get; }

        public double[] Pcm { get; } = new double[256];
        public double[] Spectra { get; } = new double[256];

        public int CodedQuantUnits { get; set; }
        public int ScaleFactorCodingMode { get; set; }
        public int[] ScaleFactors { get; } = new int[31];
        public int[] ScaleFactorsPrev { get; } = new int[31];

        public int[] Precisions { get; } = new int[30];
        public int[] PrecisionsFine { get; } = new int[30];
        public int[] PrecisionMask { get; } = new int[30];

        public int[] SpectraValuesBuffer { get; } = new int[16];
        public int[] CodebookSet { get; } = new int[30];

        public int[] QuantizedSpectra { get; } = new int[256];
        public int[] QuantizedSpectraFine { get; } = new int[256];

        public int BexMode { get; set; }
        public int BexValueCount { get; set; }
        public int[] BexValues { get; } = new int[4];
        public double[] BexScales { get; } = new double[6];
        public Atrac9Rng Rng { get; set; }

        public Channel(Block parentBlock, int channelIndex)
        {
            Block = parentBlock;
            ChannelIndex = channelIndex;
            Config = parentBlock.Config;
            Mdct = new Mdct(Config.FrameSamplesPower, Tables.ImdctWindow[Config.FrameSamplesPower - 6]);
        }

        public void UpdateCodedUnits() =>
            CodedQuantUnits = IsPrimary ? Block.QuantizationUnitCount : Block.StereoQuantizationUnit;
    }
}

// ===== Codecs/Atrac9/ChannelConfig.cs =====
namespace VGAudio.Codecs.Atrac9
{
    public class ChannelConfig
    {
        public ChannelConfig(params BlockType[] blockTypes)
        {
            BlockCount = blockTypes.Length;
            BlockTypes = blockTypes;
            foreach (BlockType type in blockTypes)
            {
                ChannelCount += Block.BlockTypeToChannelCount(type);
            }
        }

        public int BlockCount { get; }
        public BlockType[] BlockTypes { get; }
        public int ChannelCount { get; }
    }
}

// ===== Codecs/Atrac9/Frame.cs =====
namespace VGAudio.Codecs.Atrac9
{
    internal class Frame
    {
        public Atrac9Config Config { get; }
        public int FrameIndex { get; set; }
        public Block[] Blocks { get; }

        public Frame(Atrac9Config config)
        {
            Config = config;
            Blocks = new Block[config.ChannelConfig.BlockCount];

            for (int i = 0; i < config.ChannelConfig.BlockCount; i++)
            {
                Blocks[i] = new Block(this, i);
            }
        }
    }
}

// ===== Codecs/Atrac9/HuffmanCodebook.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using System;
    using VGAudio.Utilities;
    public class HuffmanCodebook
    {
        public HuffmanCodebook(short[] codes, byte[] bits, byte valueCountPower)
        {
            Codes = codes;
            Bits = bits;
            if (Codes == null || Bits == null) return;

            ValueCount = 1 << valueCountPower;
            ValueCountPower = valueCountPower;
            ValueBits = Helpers.Log2(codes.Length) >> valueCountPower;
            ValueMax = 1 << ValueBits;

            int max = 0;
            foreach (byte bitSize in bits)
            {
                max = Math.Max(max, bitSize);
            }

            MaxBitSize = max;
            Lookup = CreateLookupTable();
        }

        private byte[] CreateLookupTable()
        {
            if (Codes == null || Bits == null) return null;

            int tableSize = 1 << MaxBitSize;
            var dest = new byte[tableSize];

            for (int i = 0; i < Bits.Length; i++)
            {
                if (Bits[i] == 0) continue;
                int unusedBits = MaxBitSize - Bits[i];

                int start = Codes[i] << unusedBits;
                int length = 1 << unusedBits;
                int end = start + length;

                for (int j = start; j < end; j++)
                {
                    dest[j] = (byte)i;
                }
            }
            return dest;
        }

        public short[] Codes { get; }
        public byte[] Bits { get; }
        public byte[] Lookup { get; }
        public int ValueCount { get; }
        public int ValueCountPower { get; }
        public int ValueBits { get; }
        public int ValueMax { get; }
        public int MaxBitSize { get; }
    }
}

// ===== Codecs/Atrac9/PackedTables.cs =====
namespace VGAudio.Codecs.Atrac9
{
    internal static class PackedTables
    {
        public static HuffmanCodebook[][] GenerateHuffmanCodebooks(short[][][] codes, byte[][][] bits, byte[][] groupCounts)
        {
            var tables = new HuffmanCodebook[bits.Length][];
            for (int i = 0; i < tables.Length; i++)
            {
                if (codes[i] != null)
                {
                    tables[i] = GenerateHuffmanCodebooks(codes[i], bits[i], groupCounts[i]);
                }
            }
            return tables;
        }

        public static HuffmanCodebook[] GenerateHuffmanCodebooks(short[][] codes, byte[][] bits, byte[] groupCounts)
        {
            var tables = new HuffmanCodebook[bits.Length];
            for (int i = 0; i < tables.Length; i++)
            {
                if (codes[i] != null)
                {
                    tables[i] = new HuffmanCodebook(codes[i], bits[i], groupCounts[i]);
                }
            }
            return tables;
        }

        public static readonly byte[] Tables =
        {
            0x01, 0x82, 0x4A, 0x00, 0x00, 0xAC, 0x57, 0x07, 0xD2, 0x5B, 0x3D, 0x08, 0xC4, 0x4F, 0x08, 0x90,
            0xED, 0x7C, 0xE9, 0x65, 0xBA, 0x8F, 0x92, 0xA3, 0xE5, 0xE6, 0xF9, 0xB5, 0x08, 0x26, 0x32, 0x76,
            0xFE, 0x49, 0x5B, 0x17, 0xBC, 0x8F, 0xB2, 0x30, 0xAF, 0x58, 0x22, 0xFA, 0x44, 0x2F, 0xED, 0x4D,
            0x27, 0x21, 0xA6, 0x1D, 0x9D, 0x5B, 0x63, 0x9E, 0xEF, 0x4E, 0xBF, 0x04, 0x91, 0xF8, 0x94, 0xE3,
            0xCC, 0x3F, 0x3E, 0x8D, 0xF2, 0x53, 0xD0, 0xC8, 0xE8, 0xFB, 0xF7, 0x1B, 0xD3, 0x1B, 0xA2, 0x93,
            0xBF, 0x1A, 0xB5, 0xD6, 0x56, 0xA0, 0x5B, 0x26, 0xEE, 0xB2, 0x8A, 0xC3, 0xE2, 0x23, 0x4A, 0x0A,
            0xEE, 0xB6, 0xA0, 0xFA, 0xC1, 0x75, 0xE3, 0xF8, 0xA8, 0x91, 0x81, 0xAB, 0x3D, 0xE6, 0xDF, 0xF9,
            0x15, 0xF6, 0x2F, 0x50, 0xFA, 0xD1, 0xD4, 0x0F, 0xDD, 0xD4, 0xA9, 0xFA, 0xA9, 0x0B, 0x7F, 0xAB,
            0xF3, 0x2B, 0x89, 0x44, 0x7E, 0xDA, 0xA2, 0xA7, 0x12, 0xF9, 0xB0, 0xC8, 0x49, 0x1D, 0xD4, 0x46,
            0x8E, 0x0D, 0x1A, 0xE0, 0x3A, 0x9E, 0xE8, 0x1B, 0x59, 0xF8, 0xA1, 0x3F, 0xFE, 0xE9, 0xFC, 0x46,
            0x86, 0xFA, 0xA9, 0x9B, 0x3A, 0x65, 0x7E, 0x4B, 0x5D, 0xF8, 0x8F, 0xE7, 0xF3, 0x7B, 0x7E, 0xDA,
            0x3A, 0xFF, 0xEE, 0xEF, 0x4A, 0xAA, 0xD0, 0x09, 0x2E, 0x83, 0xCC, 0xCE, 0x74, 0x06, 0x9F, 0x76,
            0x3C, 0x99, 0x7F, 0x8C, 0xF4, 0x0F, 0xD8, 0xBF, 0x03, 0xF4, 0xB3, 0x1F, 0xF4, 0x01, 0xFD, 0xD4,
            0x4D, 0x9D, 0xAA, 0x9F, 0xBA, 0xE8, 0xF3, 0x0D, 0xD3, 0x57, 0x22, 0xE2, 0x4E, 0x9D, 0x51, 0xAE,
            0xAF, 0xB7, 0x08, 0x49, 0x87, 0x41, 0x79, 0xA1, 0x40, 0x72, 0x78, 0x68, 0x9A, 0x8C, 0x67, 0x70,
            0x3F, 0x1A, 0xB6, 0x7B, 0x1C, 0xC2, 0xA7, 0x55, 0xA1, 0x40, 0xF2, 0xF4, 0xF7, 0x95, 0x27, 0x8D,
            0xDD, 0x32, 0xE7, 0xF1, 0xD0, 0x11, 0x35, 0x5C, 0x2E, 0x4A, 0x81, 0xE4, 0xE9, 0xCF, 0xF8, 0x83,
            0xFB, 0xB4, 0x9E, 0x3F, 0xFD, 0x5E, 0x7E, 0x5A, 0x15, 0xF5, 0x53, 0x31, 0x8C, 0x02, 0x6A, 0x63,
            0x72, 0xB3, 0xF4, 0x67, 0xFC, 0x1B, 0x26, 0x3A, 0xED, 0x0D, 0x4A, 0x26, 0xA8, 0x73, 0xDD, 0x38,
            0x12, 0x55, 0x93, 0x47, 0x43, 0x1A, 0x3E, 0x35, 0xE7, 0xD3, 0x2A, 0x00, 0x3A, 0xC0, 0x2D, 0x99,
            0x8D, 0x41, 0x03, 0x16, 0xA1, 0xA0, 0xE0, 0xC3, 0x8F, 0x50, 0x41, 0xF5, 0x6B, 0x64, 0x50, 0xD2,
            0xA8, 0x48, 0x23, 0x58, 0xD1, 0xAF, 0xFD, 0x3D, 0xEB, 0x5F, 0x62, 0x3E, 0xF0, 0x0E, 0x92, 0xF1,
            0xAA, 0x22, 0xA8, 0x97, 0xDC, 0x96, 0x4F, 0x5D, 0x1F, 0x36, 0xFA, 0x0F, 0x1E, 0x0D, 0xC5, 0x7C,
            0xD9, 0xD0, 0x5D, 0xFF, 0x31, 0x3D, 0x4E, 0x80, 0x1F, 0x00, 0x03, 0x9D, 0xFC, 0x3C, 0x00, 0x2A,
            0x80, 0x7B, 0xF3, 0x5B, 0xCD, 0xAF, 0xF5, 0xAB, 0x7E, 0xED, 0xAF, 0xF6, 0x5F, 0xE7, 0x63, 0x4C,
            0x9C, 0x7E, 0x15, 0xE9, 0xA2, 0x1B, 0x57, 0x01, 0xCD, 0xFA, 0xDB, 0xE9, 0xF5, 0x7E, 0x2C, 0xE5,
            0xA3, 0xDF, 0x98, 0x77, 0xEB, 0x3F, 0x19, 0xF8, 0x44, 0xCC, 0x16, 0x1C, 0x18, 0x54, 0x50, 0xFD,
            0x35, 0xBF, 0xD6, 0xAF, 0xFA, 0xD1, 0xEE, 0x99, 0x82, 0xD6, 0xFE, 0xEB, 0x7C, 0x8C, 0x03, 0xB6,
            0xE2, 0xD7, 0x3D, 0x7A, 0xC7, 0x05, 0x34, 0xEB, 0x47, 0xB9, 0x4D, 0x2F, 0xC7, 0x77, 0x8E, 0x03,
            0x70, 0xEE, 0xFD, 0x5A, 0x9D, 0xE7, 0x1C, 0xA0, 0xB4, 0x05, 0xD5, 0x5F, 0xF3, 0x6B, 0x7D, 0xD5,
            0x3B, 0x7D, 0xAB, 0xFD, 0xD5, 0xFE, 0xEB, 0x7C, 0x6F, 0x98, 0x6E, 0xD4, 0x01, 0x11, 0x61, 0xEE,
            0x0E, 0x5A, 0x86, 0x59, 0x44, 0xFC, 0x47, 0x38, 0x22, 0x4C, 0x48, 0xC2, 0x11, 0x61, 0x2D, 0x03,
            0x50, 0x3D, 0x6F, 0xAE, 0x8C, 0xE0, 0xE5, 0xE7, 0x74, 0xE7, 0xC5, 0x17, 0x01, 0x70, 0xF9, 0xE3,
            0x58, 0x12, 0xBA, 0x90, 0x62, 0x09, 0xDA, 0x09, 0x9C, 0x11, 0x27, 0x81, 0xEC, 0xAE, 0x42, 0x03,
            0xA4, 0x25, 0xA1, 0x94, 0xCB, 0x11, 0x1F, 0x53, 0xCD, 0x41, 0xCB, 0x3C, 0x16, 0x89, 0x3C, 0xBE,
            0x2F, 0xA0, 0xB2, 0xE5, 0x8E, 0xB8, 0x63, 0xC7, 0x56, 0x43, 0xF4, 0x3E, 0xFD, 0x0D, 0xD3, 0x37,
            0xD2, 0x47, 0xD8, 0x8E, 0x32, 0xD3, 0x03, 0x48, 0x2B, 0xCA, 0xD4, 0xB6, 0xE3, 0x49, 0x54, 0x42,
            0x7F, 0x0D, 0x56, 0x40, 0x56, 0xA0, 0xBF, 0x06, 0x09, 0xD4, 0x13, 0xF8, 0x2B, 0xAA, 0x63, 0x03,
            0xED, 0xE4, 0x57, 0x3A, 0x29, 0x7A, 0x0F, 0xD7, 0x50, 0xD1, 0xD5, 0xA7, 0xB2, 0xE7, 0x44, 0xDE,
            0xA6, 0xC0, 0xD3, 0x46, 0xB4, 0xF4, 0x51, 0xC5, 0xED, 0x44, 0x4A, 0x01, 0x39, 0xDE, 0x18, 0x31,
            0x25, 0x4E, 0xC7, 0x71, 0x9C, 0x02, 0xB4, 0xE1, 0x82, 0xB0, 0x9B, 0x47, 0x20, 0x64, 0xA2, 0x1D,
            0xAD, 0xB1, 0x23, 0x1E, 0x67, 0xE7, 0xEB, 0xF5, 0xDA, 0x22, 0x9B, 0x56, 0x3A, 0x2C, 0x80, 0xD0,
            0xAE, 0xE8, 0xFC, 0xE0, 0x9F, 0xDD, 0x3D, 0x36, 0x66, 0xFE, 0xAA, 0xDE, 0x00, 0x2F, 0xEC, 0xC1,
            0x58, 0x6A, 0x5C, 0x2E, 0xD7, 0x57, 0x13, 0x04, 0xE7, 0x74, 0xC0, 0xD5, 0xE1, 0x88, 0x07, 0xF5,
            0xE5, 0x3A, 0xDD, 0x2F, 0x2F, 0x2F, 0x50, 0x85, 0x2C, 0x2D, 0x59, 0xA0, 0x79, 0x82, 0xA8, 0x8E,
            0xCB, 0xE5, 0x42, 0xDD, 0x4B, 0x21, 0xFA, 0x0E, 0x57, 0x1C, 0x7A, 0xFD, 0xFA, 0x35, 0x1D, 0x8D,
            0xD7, 0x34, 0xF1, 0x08, 0xBC, 0x38, 0xDC, 0x0D, 0xFF, 0x71, 0xDC, 0x74, 0x6E, 0x7A, 0x0E, 0x62,
            0x32, 0x7A, 0x43, 0x37, 0xFA, 0x0A, 0xA5, 0xD6, 0xA6, 0x0E, 0x8B, 0x74, 0xB7, 0xDE, 0x17, 0x20,
            0x9D, 0xBD, 0xDD, 0x0E, 0x75, 0x2B, 0xF0, 0xBF, 0x01, 0x46, 0x73, 0xF0, 0x87, 0xE4, 0x2F, 0x22,
            0x1F, 0x6B, 0xCC, 0x7C, 0xC5, 0x79, 0x69, 0xF4, 0xE6, 0x23, 0xBD, 0xFB, 0x74, 0xFA, 0xF0, 0xE9,
            0xF8, 0xF8, 0xA9, 0xCD, 0xF7, 0xE7, 0x2F, 0x3C, 0xDF, 0x5F, 0xBE, 0x74, 0xCD, 0xB3, 0x1B, 0x98,
            0xFD, 0x51, 0x9E, 0x9E, 0x0D, 0xED, 0xB8, 0x09, 0x7D, 0x9F, 0xC8, 0xB1, 0x4E, 0x07, 0x1D, 0xA7,
            0xD6, 0x85, 0x84, 0xA7, 0xE5, 0xDE, 0xE3, 0x79, 0x2A, 0xE2, 0x2D, 0x2F, 0x60, 0x2C, 0xAD, 0x97,
            0xBD, 0xB4, 0x57, 0x87, 0xEF, 0x4C, 0x27, 0x98, 0x8F, 0x4D, 0xF9, 0xB4, 0xF4, 0xE3, 0xCA, 0xC8,
            0xDD, 0xE3, 0xFC, 0x8A, 0xDD, 0x23, 0x13, 0x73, 0xA7, 0x4E, 0xB9, 0x64, 0x56, 0x12, 0x19, 0xA4,
            0xE0, 0x6E, 0x0B, 0x78, 0xED, 0x96, 0x06, 0x4D, 0xC0, 0xB2, 0xE5, 0xEE, 0xC0, 0xE3, 0x47, 0x3F,
            0xD3, 0x18, 0xC1, 0x35, 0x6C, 0x22, 0x62, 0xCE, 0xC5, 0xFF, 0x57, 0x80, 0x3E, 0x74, 0x73, 0xF5,
            0x2F, 0x53, 0x3F, 0xEB, 0xBA, 0x4E, 0x41, 0x9F, 0xFA, 0xBB, 0xFF, 0xC0, 0xFC, 0xB1, 0x5B, 0x82,
            0xE5, 0x41, 0x9A, 0xBB, 0x2D, 0xB7, 0x05, 0xAC, 0x34, 0x72, 0xB7, 0x05, 0x0B, 0xFD, 0x7D, 0x1E,
            0x7C, 0xCE, 0xFF, 0xA3, 0xBF, 0xFB, 0xED, 0x1F, 0xCD, 0xAF, 0xA9, 0x17, 0xFA, 0x59, 0x37, 0x75,
            0xAA, 0xFE, 0xD8, 0xFC, 0x27, 0x26, 0xDF, 0x6A, 0x80, 0xC3, 0xF6, 0x41, 0x9A, 0xBB, 0x2D, 0x85,
            0x2D, 0xE8, 0x98, 0x7F, 0xFC, 0xD8, 0xED, 0xF5, 0xF1, 0x74, 0xFE, 0x9F, 0xEB, 0x57, 0xFF, 0x5F,
            0xA2, 0xDB, 0x76, 0xBE, 0xFF, 0x40, 0xDF, 0x6F, 0x85, 0xAF, 0x84, 0xD7, 0x11, 0x7B, 0xB6, 0x2E,
            0xA2, 0xD3, 0xFA, 0x72, 0x99, 0x4C, 0x27, 0xF3, 0x25, 0xA5, 0x52, 0x20, 0xB9, 0xEF, 0xB9, 0x54,
            0x3D, 0x92, 0x54, 0xE4, 0x6E, 0xCF, 0xB6, 0xB6, 0x84, 0x03, 0xF9, 0xB9, 0x24, 0xA3, 0x40, 0x72,
            0xCF, 0x1F, 0xBA, 0xF6, 0x7C, 0x26, 0xFD, 0xC4, 0x62, 0xD3, 0x32, 0x47, 0xDE, 0x74, 0xE3, 0x64,
            0x6A, 0x2E, 0xF1, 0x28, 0x90, 0x3C, 0xFD, 0x1C, 0x75, 0xB6, 0xBB, 0x1A, 0x2D, 0xE4, 0xD6, 0x52,
            0x62, 0xFB, 0xA8, 0x68, 0xDB, 0x60, 0x54, 0xF0, 0x5B, 0x63, 0xE5, 0xAC, 0x03, 0x12, 0xE3, 0x6C,
            0xD1, 0x96, 0xCD, 0x0F, 0x72, 0x47, 0xC8, 0xC4, 0x52, 0x18, 0x14, 0x1C, 0x07, 0xEA, 0x4A, 0x38,
            0xA9, 0x73, 0x1C, 0xA0, 0x82, 0xEA, 0xAF, 0xF9, 0xB5, 0x7E, 0xD1, 0x07, 0xDB, 0xFB, 0x1B, 0xB5,
            0xFF, 0x98, 0xCF, 0x68, 0xAC, 0xF9, 0x8E, 0xBE, 0xEF, 0x7C, 0x62, 0xFE, 0xC8, 0xD7, 0x38, 0xA5,
            0x16, 0xF5, 0x6D, 0xC9, 0xCF, 0xAA, 0xA1, 0xEF, 0x31, 0xB6, 0xF5, 0x97, 0x34, 0xFB, 0xFF, 0xF7,
            0x2B, 0xFF, 0x5A, 0x5F, 0xF5, 0x4E, 0xDF, 0x40, 0xC7, 0xE2, 0x03, 0xFD, 0xD5, 0xFE, 0xEB, 0x7C,
            0x07, 0x63, 0x7E, 0xF7, 0x63, 0xFE, 0xF5, 0x4F, 0x12, 0xF5, 0x6C, 0x85, 0x8F, 0xF1, 0x7C, 0x3E,
            0xC0, 0x10, 0xBC, 0xF3, 0x51, 0xFA, 0x4F, 0x14, 0xFE, 0xCB, 0xF3, 0x57, 0x5E, 0xEB, 0x57, 0xFD,
            0x3B, 0x1E, 0xF3, 0x27, 0xC7, 0x25, 0x50, 0xE7, 0xF3, 0x5B, 0xE1, 0x46, 0x78, 0xB5, 0x58, 0x2A,
            0xF5, 0xF8, 0xBF, 0x27, 0x55, 0x09, 0xE6, 0x7F, 0xE5, 0x47, 0x73, 0x37, 0xB0, 0xEF, 0x5F, 0x00,
            0x04, 0xB4, 0xE9, 0xF7, 0x27, 0x82, 0xC8, 0xDD, 0x66, 0xDC, 0x8F, 0x60, 0x7B, 0xB4, 0x3D, 0x40,
            0x20, 0xB4, 0xD5, 0xD2, 0xFC, 0x05, 0x58, 0x2E, 0xA0, 0x41, 0x76, 0x57, 0x2A, 0x41, 0x2B, 0x0A,
            0x84, 0xC7, 0xC2, 0x4C, 0xDC, 0x2D, 0x80, 0xB3, 0x8A, 0x48, 0x98, 0x48, 0xE7, 0xD6, 0x38, 0xD3,
            0x01, 0x78, 0x33, 0xB7, 0xEC, 0xD3, 0x73, 0x37, 0xA9, 0x5B, 0x81, 0x18, 0xE5, 0x1B, 0xE1, 0x95,
            0x7D, 0x00, 0xCF, 0xD6, 0xE6, 0xCF, 0x17, 0xEC, 0x4F, 0xD7, 0xEA, 0xF6, 0x34, 0xAB, 0x1C, 0xAC,
            0xBB, 0x3D, 0x9F, 0xA4, 0xC8, 0xEF, 0x3A, 0xA6, 0x8F, 0x9A, 0x3F, 0xBD, 0x30, 0x1F, 0x7B, 0x51,
            0xDB, 0xFB, 0x2A, 0x0D, 0xAC, 0x53, 0xB1, 0x9D, 0xCA, 0xAA, 0x9F, 0x85, 0xAA, 0x6E, 0xD5, 0xAF,
            0xD8, 0x9B, 0x80, 0xAD, 0xFA, 0xFF, 0x11, 0x63, 0x0F, 0x40, 0x7E, 0x67, 0xDB, 0xBF, 0x40, 0xD7,
            0xFE, 0x7D, 0xDB, 0x1D, 0xB3, 0x3B, 0xB6, 0x6D, 0x77, 0x6C, 0xDB, 0xB6, 0x6D, 0x5C, 0x0E, 0x2F,
            0xC6, 0x46, 0x30, 0xB6, 0x6D, 0x1B, 0xB1, 0x33, 0xB6, 0xED, 0x79, 0x55, 0xFD, 0x67, 0x4A, 0xFD,
            0x7C, 0x57, 0x99, 0x47, 0xFB, 0x73, 0xF4, 0xDF, 0xDF, 0xAB, 0xAD, 0x0B, 0x2F, 0x6A, 0xB5, 0xFF,
            0xDB, 0x45, 0x4D, 0x09, 0x94, 0x94, 0x25, 0x03, 0xB9, 0x00, 0xB2, 0xE5, 0x20, 0x53, 0x86, 0x1C,
            0x34, 0x94, 0x61, 0x7C, 0x50, 0x1B, 0x40, 0x59, 0xAB, 0x83, 0x9A, 0x8A, 0x92, 0xA9, 0x01, 0x72,
            0x95, 0x51, 0x03, 0x6B, 0x02, 0x20, 0x53, 0x2D, 0x4C, 0x88, 0x62, 0x1E, 0xC2, 0xA3, 0x6A, 0xB9,
            0x2F, 0xC5, 0x83, 0x29, 0x80, 0x5C, 0xCB, 0x83, 0x49, 0xC1, 0x50, 0x4C, 0x8B, 0x9E, 0x06, 0xA2,
            0x07, 0x80, 0x31, 0x7A, 0x63, 0x88, 0xA2, 0x34, 0xB5, 0x32, 0xF8, 0x34, 0xD5, 0x5D, 0x4F, 0xF4,
            0x03, 0x50, 0xD6, 0x67, 0x29, 0x06, 0xF8, 0x57, 0x2B, 0xEE, 0x11, 0x3C, 0x2C, 0xC7, 0xC4, 0x60,
            0x45, 0x00, 0xD4, 0xF6, 0x40, 0x8A, 0xFB, 0x53, 0x4D, 0x7C, 0x92, 0x62, 0x55, 0x94, 0xD1, 0x1F,
            0x9F, 0xA7, 0x00, 0x7A, 0xE8, 0x8B, 0x5E, 0x8A, 0x12, 0xA6, 0x06, 0xC3, 0x8C, 0x36, 0x18, 0x7D,
            0x00, 0xF4, 0xD2, 0x1D, 0x83, 0x24, 0xB2, 0x90, 0x2D, 0x25, 0x0F, 0x95, 0x01, 0x24, 0x2A, 0x21,
            0x1F, 0x9B, 0x83, 0x31, 0xC6, 0xFA, 0x00, 0x5B, 0x00, 0x4C, 0xF0, 0x1D, 0xB6, 0x29, 0x4A, 0x18,
            0x8D, 0x2D, 0x31, 0xDE, 0x56, 0x7C, 0x0F, 0x60, 0x9C, 0xCD, 0xF8, 0x50, 0x9A, 0x9D, 0xD8, 0x61,
            0x63, 0x1C, 0x0E, 0x0E, 0x05, 0xC0, 0x28, 0x1F, 0x04, 0x5F, 0xA7, 0x26, 0xDB, 0x1F, 0xBC, 0x1F,
            0x1F, 0xC5, 0x5B, 0xC1, 0xAB, 0x01, 0xB0, 0x2D, 0x5E, 0x08, 0x8E, 0x85, 0x22, 0x4C, 0xF2, 0x45,
            0x8A, 0x13, 0xF1, 0x4E, 0xBC, 0x14, 0xEC, 0x0B, 0x80, 0x15, 0xDE, 0x08, 0x9E, 0x0F, 0xFF, 0x62,
            0xE9, 0xB6, 0x63, 0x97, 0x91, 0xBE, 0x4A, 0xF1, 0x61, 0x00, 0x6C, 0x8A, 0x83, 0xC1, 0x91, 0x98,
            0xE8, 0x78, 0xF0, 0x65, 0x6A, 0xB9, 0xE7, 0x82, 0x37, 0x03, 0xE0, 0xDD, 0xD8, 0x1B, 0xBC, 0x1C,
            0x8A, 0x30, 0xC5, 0x7B, 0xC1, 0x81, 0xD8, 0x1A, 0x47, 0x83, 0x17, 0x03, 0xE0, 0xE3, 0x78, 0x25,
            0x78, 0x3B, 0x02, 0x84, 0x1C, 0x55, 0xD0, 0x1A, 0x40, 0xAE, 0x56, 0xA8, 0x2A, 0xCB, 0x41, 0xB4,
            0xB4, 0xD4, 0x4F, 0x38, 0x00, 0xA0, 0xB4, 0x6F, 0xB0, 0x4F, 0x51, 0xB2, 0xB5, 0xC0, 0x21, 0xA5,
            0xEC, 0xC5, 0xB7, 0x00, 0x96, 0xD9, 0x8F, 0x9F, 0x95, 0x70, 0x18, 0x75, 0xED, 0xB6, 0x17, 0x47,
            0x00, 0x54, 0xF4, 0x1B, 0x7E, 0x55, 0xCE, 0x51, 0xFC, 0xE8, 0x2B, 0xFB, 0x71, 0x29, 0x80, 0x5D,
            0x71, 0x19, 0xF6, 0x28, 0x4A, 0xBE, 0xEF, 0x70, 0xC8, 0x17, 0xAE, 0xC0, 0xEB, 0x00, 0x76, 0xC4,
            0x71, 0x5C, 0xEC, 0x5F, 0xAD, 0xA4, 0x3A, 0x38, 0xA2, 0x82, 0x5F, 0xF0, 0x3B, 0x80, 0x3D, 0x0E,
            0x63, 0x9F, 0x3C, 0x07, 0xF1, 0xBD, 0xED, 0x71, 0x11, 0x4E, 0x00, 0xF8, 0xD2, 0x6B, 0xB8, 0x52,
            0x51, 0xCA, 0xFB, 0x01, 0xC7, 0xEC, 0x8C, 0xDD, 0xB8, 0x1C, 0xC0, 0xD7, 0x2E, 0xC1, 0x01, 0xB5,
            0xFF, 0xEB, 0x9E, 0x11, 0x52, 0xAA, 0x69, 0x84, 0xC6, 0xAA, 0x4B, 0x54, 0x50, 0x43, 0x27, 0xB3,
            0x91, 0x2E, 0xD4, 0x56, 0x49, 0x3D, 0xCB, 0x15, 0xC3, 0xAB, 0x56, 0x69, 0xA9, 0x8E, 0x12, 0x5E,
            0xD2, 0x37, 0xE8, 0x13, 0x3B, 0x8C, 0x72, 0x32, 0xEA, 0x1A, 0x69, 0xBB, 0xDE, 0x41, 0xBF, 0x78,
            0x59, 0x49, 0x95, 0xB5, 0xB0, 0xD2, 0x2B, 0x28, 0x6E, 0x85, 0xFA, 0x2A, 0xAA, 0x85, 0x34, 0xCC,
            0xD1, 0x59, 0x4D, 0x89, 0x2C, 0xE5, 0x4C, 0xC5, 0x34, 0xE5, 0x65, 0x4B, 0x93, 0x52, 0xC5, 0x03,
            0x28, 0xAD, 0xBA, 0x50, 0x4C, 0x31, 0xE5, 0xCC, 0x0D, 0x9A, 0x2A, 0xAB, 0xA4, 0x89, 0x6E, 0x33,
            0xD5, 0x7D, 0x78, 0xD0, 0x9C, 0xB8, 0x1F, 0x27, 0x9B, 0xE4, 0x3E, 0xB3, 0xE3, 0x01, 0xDC, 0x6F,
            0x9A, 0xDB, 0x15, 0x57, 0x42, 0x19, 0x4D, 0x30, 0x2F, 0xCA, 0x2B, 0x2E, 0x1D, 0xD5, 0x94, 0xC2,
            0x83, 0xAA, 0x4A, 0x90, 0xA3, 0x83, 0xCF, 0xF0, 0xB9, 0x8E, 0x72, 0x65, 0xE9, 0x62, 0xA9, 0x83,
            0xC1, 0xE3, 0xD6, 0x28, 0xD0, 0xCA, 0x7C, 0x4F, 0x19, 0x9F, 0x50, 0x32, 0x79, 0xD6, 0x12, 0x7B,
            0xDD, 0x12, 0xC5, 0x92, 0xAC, 0x84, 0xDC, 0x64, 0x52, 0x72, 0x24, 0x38, 0xD9, 0x3E, 0x87, 0x63,
            0x62, 0x92, 0x93, 0x90, 0x9D, 0x14, 0x4F, 0x6E, 0x8D, 0xD6, 0x16, 0x7B, 0x46, 0x89, 0x84, 0x09,
            0xC9, 0xD3, 0x16, 0xC8, 0xD6, 0xCD, 0x6A, 0x8F, 0xE1, 0x50, 0x2C, 0xD3, 0xD5, 0x7F, 0x3B, 0x95,
            0x4B, 0xC8, 0x53, 0xCA, 0x17, 0xEA, 0x98, 0xE8, 0x3B, 0xEB, 0xB1, 0xC1, 0xF7, 0x26, 0xA9, 0xEB,
            0x4B, 0xA5, 0xE5, 0x17, 0x4E, 0x44, 0x15, 0xED, 0x4C, 0x56, 0xC6, 0x15, 0xDE, 0x09, 0x72, 0x5D,
            0xAF, 0xB3, 0x69, 0x56, 0xC8, 0x57, 0xD1, 0x52, 0x74, 0x53, 0x2E, 0x52, 0x6E, 0x73, 0x43, 0x6C,
            0xC4, 0xC5, 0xDE, 0x8F, 0x3B, 0xE5, 0x6A, 0x19, 0xDB, 0x14, 0x77, 0xD0, 0x6F, 0x51, 0x26, 0x9A,
            0xA5, 0x4E, 0x51, 0x4A, 0x9B, 0x98, 0x9C, 0x30, 0x2D, 0x69, 0x1D, 0x65, 0xFD, 0x51, 0xD3, 0x54,
            0x7E, 0x6C, 0x92, 0x63, 0xB8, 0x1F, 0x0C, 0x75, 0x57, 0x8C, 0x8E, 0x4F, 0x92, 0xDD, 0x38, 0xE0,
            0x40, 0xD2, 0x3E, 0x7E, 0x8D, 0x55, 0x7E, 0x35, 0xCE, 0x48, 0xA5, 0xFC, 0xC3, 0x07, 0x51, 0x29,
            0x3E, 0x4B, 0xBE, 0xD2, 0x05, 0x05, 0xBE, 0xB4, 0x2F, 0x29, 0x1D, 0xDF, 0xC6, 0xE5, 0x85, 0x69,
            0xFE, 0x93, 0xED, 0xF1, 0x83, 0xA5, 0xC9, 0x5E, 0x2B, 0x75, 0x42, 0x7D, 0x2B, 0x6C, 0xB1, 0x24,
            0xF9, 0xD9, 0xCD, 0xF1, 0x57, 0xC5, 0x5C, 0x17, 0x5D, 0xF4, 0x4D, 0x5E, 0xB3, 0x56, 0x1D, 0x35,
            0x50, 0x5B, 0x47, 0x6B, 0x6C, 0xD3, 0x27, 0xB9, 0xD4, 0xB8, 0x50, 0x84, 0xE2, 0xC6, 0xC6, 0x25,
            0x7A, 0x27, 0x5B, 0xAD, 0xD6, 0x41, 0x2D, 0xD4, 0x54, 0xD7, 0x3A, 0xAF, 0xEB, 0x97, 0x74, 0x75,
            0x7D, 0xEC, 0xF1, 0x17, 0x37, 0xC5, 0x4F, 0x16, 0x27, 0x9B, 0x2D, 0x57, 0x0F, 0x9D, 0xAD, 0xB2,
            0xCF, 0xB2, 0xE4, 0x47, 0x3B, 0xE2, 0xCF, 0x46, 0xA9, 0xE3, 0x32, 0xDF, 0x44, 0xA9, 0xD8, 0x9B,
            0x7C, 0xA1, 0x1B, 0xBA, 0xFA, 0xDA, 0xE7, 0x49, 0xE5, 0xF8, 0x30, 0xFE, 0xA9, 0xB4, 0x5C, 0x63,
            0xFD, 0x62, 0xA5, 0x5F, 0xA2, 0x5D, 0xEC, 0x4F, 0xF6, 0x63, 0x8F, 0x4F, 0x93, 0x31, 0x71, 0x77,
            0x0C, 0xF3, 0xA3, 0x11, 0x0E, 0xD9, 0x28, 0x2F, 0x9A, 0xA4, 0xFE, 0xA0, 0x8C, 0x56, 0x31, 0x35,
            0x61, 0x4A, 0xD2, 0x36, 0x4A, 0x3B, 0x55, 0xF3, 0x54, 0xD9, 0xF8, 0x3D, 0x96, 0x29, 0x66, 0xAB,
            0x16, 0x91, 0xE3, 0x0E, 0xEF, 0xC5, 0x45, 0xD8, 0xE4, 0xC6, 0xB8, 0x5D, 0xA2, 0x7C, 0x14, 0x08,
            0xC5, 0x55, 0x90, 0x67, 0xB9, 0xA9, 0x3A, 0xB9, 0x4E, 0x0E, 0xDE, 0x8D, 0x2B, 0x95, 0x35, 0x45,
            0x7B, 0x55, 0x95, 0x17, 0xAA, 0xA9, 0x25, 0xCF, 0x6C, 0x9F, 0xC8, 0x22, 0x88, 0xC8, 0xF6, 0xA9,
            0x39, 0xF2, 0xD5, 0x56, 0x5D, 0x25, 0x2D, 0x8C, 0x75, 0x89, 0x1C, 0x67, 0x69, 0x12, 0xD7, 0xE0,
            0x7A, 0xCD, 0xE3, 0x5C, 0x25, 0x5D, 0x69, 0x82, 0x8E, 0x4A, 0x18, 0xED, 0x21, 0x57, 0xC4, 0x9F,
            0xAC, 0x8D, 0x9B, 0x9C, 0x86, 0x33, 0xDD, 0xEA, 0xF2, 0x38, 0xDF, 0xEB, 0xF1, 0xA8, 0x11, 0x52,
            0x2E, 0xB2, 0x37, 0xEE, 0xB3, 0x3C, 0xFA, 0x3A, 0xCB, 0x74, 0xCC, 0x73, 0xBE, 0x87, 0xAD, 0x8A,
            0xBB, 0xED, 0x89, 0xCB, 0x8D, 0xF4, 0x99, 0x36, 0x56, 0xC7, 0x03, 0x2E, 0xF3, 0x07, 0xBD, 0xD1,
            0xCF, 0x12, 0x17, 0x7B, 0xD4, 0xB2, 0xF8, 0xAB, 0xF0, 0x92, 0x76, 0x16, 0xC7, 0x6D, 0x2E, 0xF1,
            0x17, 0x43, 0x75, 0x43, 0x7B, 0x83, 0x2C, 0xB2, 0xC3, 0x9D, 0x16, 0xC5, 0xA9, 0xF6, 0x47, 0x2A,
            0xAE, 0x72, 0x8E, 0xF9, 0x06, 0x6B, 0xA3, 0x05, 0x9A, 0xEA, 0x6A, 0x80, 0x3F, 0xBB, 0xD0, 0x8D,
            0x16, 0xC4, 0x3D, 0xAE, 0xB0, 0xD4, 0x6C, 0xDD, 0x75, 0xD0, 0x4C, 0x23, 0x34, 0xD4, 0x5A, 0x67,
            0xBD, 0xCC, 0x72, 0xAA, 0x5D, 0x8A, 0x72, 0xAF, 0x9D, 0x4E, 0x31, 0x53, 0x4F, 0x9D, 0xB4, 0xD2,
            0x00, 0x8D, 0x35, 0xD7, 0x51, 0x0F, 0x73, 0x2C, 0x73, 0xA5, 0x03, 0x31, 0x3F, 0x6E, 0x70, 0x81,
            0x3F, 0xE9, 0xAF, 0x8B, 0x26, 0x68, 0xA9, 0xAD, 0x21, 0x16, 0x38, 0xD7, 0xD5, 0x92, 0x78, 0xD9,
            0x29, 0x16, 0xC6, 0x1D, 0xB6, 0x5B, 0x68, 0xA0, 0x76, 0x28, 0x30, 0xCC, 0x5F, 0x5D, 0xEA, 0x76,
            0x4B, 0xA2, 0xBD, 0x51, 0xF8, 0x8B, 0xA5, 0xF1, 0x88, 0x8B, 0x2C, 0xD6, 0x17, 0x7D, 0xFC, 0xD1,
            0xE5, 0x1E, 0xB4, 0x26, 0xDA, 0xFA, 0x5C, 0xE2, 0x32, 0xBB, 0xE3, 0x2E, 0x2B, 0xE3, 0x21, 0xE7,
            0x99, 0x8B, 0x19, 0xCE, 0xD6, 0xCF, 0x8A, 0xB8, 0xDF, 0xBE, 0xB8, 0x58, 0x49, 0xC3, 0x3D, 0xE2,
            0xB5, 0x38, 0xCF, 0x65, 0x71, 0x8B, 0x33, 0x70, 0xBA, 0x9B, 0xAD, 0x8B, 0x3F, 0xBB, 0x32, 0x1E,
            0x36, 0x46, 0x65, 0x1D, 0x8C, 0x77, 0x85, 0x12, 0xCE, 0xD1, 0x2C, 0xAE, 0xC3, 0xB5, 0x9A, 0xC6,
            0xD9, 0x72, 0x5D, 0x6A, 0x9C, 0x96, 0x52, 0x52, 0x5A, 0x20, 0xA5, 0x98, 0xDD, 0x71, 0x4B, 0x70,
            0x6B, 0xEC, 0x89, 0xE2, 0x12, 0xA1, 0xA5, 0x44, 0x35, 0x29, 0xCB, 0x3D, 0x67, 0xAB, 0x0F, 0xE2,
            0xB1, 0x58, 0x1B, 0x6C, 0x8B, 0x27, 0xE3, 0xE3, 0x78, 0xD5, 0x1E, 0xAB, 0x64, 0xCB, 0xB3, 0xD0,
            0x27, 0x8E, 0xC7, 0xCE, 0x78, 0x21, 0x6E, 0x88, 0xD9, 0xC1, 0x92, 0xB8, 0x39, 0x5E, 0x8F, 0xCF,
            0xE3, 0x58, 0x7C, 0x6C, 0x89, 0x0F, 0xBC, 0xE0, 0x91, 0x78, 0x25, 0x0E, 0xC7, 0x3D, 0xB1, 0x3C,
            0x46, 0x07, 0xA3, 0x62, 0x55, 0xDC, 0x1E, 0x07, 0x62, 0x5F, 0xF4, 0x4A, 0x5E, 0x76, 0xD4, 0x7A,
            0xDD, 0x93, 0x97, 0xE2, 0x81, 0xB8, 0x2E, 0xC6, 0x46, 0xFF, 0xA0, 0x4F, 0x4C, 0x8B, 0x1D, 0xF1,
            0x70, 0x1C, 0x8A, 0x4F, 0x63, 0x8B, 0x87, 0xE2, 0x68, 0x3C, 0x15, 0x77, 0xC4, 0xE6, 0x98, 0x18,
            0x03, 0xA3, 0x13, 0x3A, 0xEA, 0x17, 0x8B, 0x62, 0x53, 0xDC, 0x1D, 0xCF, 0xC7, 0x89, 0x78, 0x26,
            0xEE, 0x8B, 0x9D, 0x31, 0x3F, 0xA6, 0xC7, 0xE0, 0x68, 0xA6, 0x0E, 0xEA, 0xEB, 0x6A, 0x44, 0x4C,
            0x89, 0x65, 0x71, 0x6D, 0x3C, 0x1A, 0x57, 0xC5, 0xEA, 0x98, 0x19, 0x43, 0xA3, 0x7B, 0x34, 0xD1,
            0x48, 0x61, 0x7E, 0x35, 0x54, 0xA0, 0x57, 0x4C, 0x88, 0x79, 0xB1, 0x21, 0x14, 0xE1, 0xEA, 0x58,
            0x1F, 0x73, 0x63, 0x7C, 0xF4, 0x8C, 0x6E, 0x1A, 0xA8, 0x81, 0xDA, 0x1A, 0x6B, 0xAA, 0x47, 0x0C,
            0x8B, 0x59, 0xB1, 0x26, 0x9E, 0x8D, 0x47, 0xE2, 0x9A, 0x58, 0x1A, 0x93, 0x63, 0x78, 0x74, 0x51,
            0x0F, 0x75, 0x35, 0x37, 0x24, 0x66, 0xC4, 0x82, 0xD8, 0x15, 0xF7, 0xC7, 0xC3, 0x71, 0x3C, 0x9E,
            0x8B, 0xBB, 0x62, 0x63, 0x2C, 0x8C, 0xBE, 0xD1, 0x01, 0x9D, 0x0D, 0x8A, 0x49, 0xB1, 0x25, 0xEE,
            0x8C, 0xA7, 0xE3, 0x58, 0x1C, 0xB3, 0xD9, 0x27, 0x71, 0x30, 0x1E, 0x8A, 0xED, 0x31, 0x35, 0x7A,
            0x07, 0x03, 0x62, 0x5C, 0x5C, 0x1F, 0x0F, 0xC6, 0xCB, 0xD1, 0x23, 0xD9, 0xE0, 0x43, 0x2F, 0xE9,
            0x99, 0xEC, 0x8D, 0xFD, 0x71, 0x5B, 0xAC, 0x8C, 0x91, 0xC1, 0x98, 0x58, 0x11, 0xF7, 0xC6, 0x91,
            0x78, 0x35, 0x1E, 0x8D, 0x17, 0xE5, 0x5B, 0xEC, 0x23, 0x47, 0xE3, 0xB3, 0x78, 0x2D, 0x6E, 0x8A,
            0xC5, 0xC1, 0x9C, 0xB8, 0x31, 0x5E, 0x8C, 0x5D, 0x71, 0x22, 0x3E, 0xB5, 0x48, 0x75, 0x59, 0x56,
            0xDA, 0xED, 0x15, 0x1F, 0xC5, 0x13, 0xB1, 0x35, 0x58, 0x17, 0x8F, 0xC7, 0x87, 0xB1, 0xCD, 0xF3,
            0x56, 0x48, 0x48, 0xF3, 0x7B, 0xD4, 0x90, 0x51, 0x22, 0x43, 0x4E, 0x5A, 0x93, 0x32, 0xE5, 0x4A,
            0x65, 0x34, 0xAB, 0x53, 0x6A, 0xE8, 0x60, 0x43, 0x86, 0x95, 0xAE, 0xDB, 0x3C, 0xB3, 0x74, 0xF9,
            0xB2, 0x4D, 0xD3, 0x73, 0x23, 0xB3, 0xA4, 0x1A, 0x52, 0x32, 0xAA, 0xE4, 0x75, 0xAB, 0x50, 0xAA,
            0x4B, 0xBB, 0x72, 0x0B, 0xEB, 0xD5, 0xD9, 0xFD, 0x9A, 0xD7, 0xF7, 0xD4, 0xAD, 0xBF, 0xA8, 0x7C,
            0xFB, 0xAE, 0xA5, 0x2B, 0x16, 0xE4, 0x57, 0xCD, 0x8C, 0xA4, 0x86, 0x44, 0x4A, 0x16, 0xCA, 0x69,
            0xA6, 0x84, 0x89, 0x72, 0x64, 0xA9, 0xE4, 0x0E, 0xAD, 0xB4, 0x30, 0x33, 0xA6, 0x07, 0x33, 0x62,
            0x56, 0xB4, 0xD4, 0xDA, 0x9D, 0x2A, 0xCB, 0x96, 0x6B, 0x92, 0x92, 0x9A, 0x2B, 0x2F, 0x64, 0xFB,
            0xB7, 0xCE, 0xE8, 0xAE, 0x78, 0x46, 0x95, 0x72, 0x39, 0x69, 0xDD, 0x9A, 0xD5, 0x2A, 0x91, 0x61,
            0xE2, 0xD0, 0xEE, 0x35, 0x5A, 0xB4, 0xAA, 0x53, 0xA6, 0x58, 0x6A, 0xFD, 0xF8, 0x9E, 0xB5, 0x72,
            0xB2, 0xBE, 0xFB, 0xE6, 0x92, 0x8B, 0x5C, 0x7C, 0xE9, 0xB7, 0xDF, 0x67, 0xE7, 0xD6, 0xEE, 0x35,
            0x61, 0x43, 0x52, 0xBC, 0x6C, 0xDD, 0xD6, 0x2D, 0x6B, 0xF6, 0x18, 0x36, 0x29, 0x32, 0x4B, 0xD6,
            0x6E, 0x5E, 0x90, 0x9E, 0x5B, 0xBE, 0x6A, 0x66, 0xD2, 0x5D, 0x86, 0x12, 0xD2, 0x94, 0x53, 0x4A,
            0x06, 0xEA, 0xA9, 0x22, 0x4F, 0x9A, 0xC9, 0x06, 0xEA, 0xA2, 0x82, 0x87, 0x64, 0xC8, 0x32, 0x5E,
            0x37, 0xED, 0x94, 0x73, 0x8F, 0xBB, 0x9C, 0x65, 0xBE, 0xAD, 0xB1, 0x39, 0xEA, 0x45, 0x9D, 0xD8,
            0x6F, 0x2F, 0xF6, 0x39, 0xA0, 0x6E, 0xD4, 0x8F, 0x2D, 0xB1, 0x2D, 0x16, 0x38, 0xDB, 0xDD, 0xEE,
            0x55, 0x5E, 0x7B, 0x05, 0x26, 0xC8, 0x96, 0xE9, 0x61, 0x15, 0x75, 0x35, 0xC8, 0x14, 0xE9, 0xF2,
            0x55, 0x55, 0x5F, 0xC8, 0x54, 0x5A, 0x79, 0xE9, 0x4A, 0x4A, 0xBA, 0xCB, 0xA4, 0x70, 0xF8, 0xE5,
            0x14, 0xD3, 0x4A, 0x33, 0xD5, 0x94, 0x33, 0xD3, 0x44, 0x9D, 0xD4, 0x53, 0xC3, 0x1D, 0x3A, 0x68,
            0xA2, 0x96, 0xC7, 0x4C, 0x35, 0xD0, 0x29, 0xF1, 0x97, 0x98, 0x1E, 0x0F, 0x38, 0xC7, 0x59, 0x9E,
            0x49, 0x3D, 0x95, 0x5A, 0x19, 0xCB, 0x83, 0x15, 0xB1, 0x2A, 0x9E, 0x4E, 0x3D, 0x9B, 0x3A, 0xDB,
            0xB9, 0x1E, 0x34, 0x23, 0xFE, 0x1A, 0xA7, 0xC6, 0x20, 0xD3, 0x3C, 0xAE, 0xB6, 0xA6, 0x3A, 0xBA,
            0x53, 0x4D, 0xF5, 0x75, 0x36, 0xC9, 0x2C, 0xE5, 0x55, 0xD7, 0x5C, 0x6B, 0xC5, 0x95, 0x2F, 0x9C,
            0xDA, 0x50, 0xFB, 0xBF, 0x3E, 0x43, 0xAA, 0xA9, 0xA0, 0x18, 0x3A, 0x68, 0xA5, 0x81, 0x5A, 0xAA,
            0x28, 0xA3, 0x84, 0x0C, 0x6B, 0x2D, 0x36, 0xDD, 0x50, 0xDD, 0x0A, 0xA3, 0x51, 0x49, 0x19, 0x39,
            0x7E, 0x71, 0xD4, 0x33, 0xAE, 0x73, 0x9E, 0x53, 0x8C, 0xD7, 0x53, 0x77, 0x8D, 0xCC, 0xB7, 0xD9,
            0x42, 0x63, 0xF5, 0xD7, 0x5D, 0x33, 0x0D, 0x54, 0x50, 0x4A, 0x96, 0x8F, 0x1C, 0x77, 0x83, 0x4B,
            0x5C, 0x60, 0xA3, 0xF5, 0x26, 0x16, 0xAE, 0x72, 0x03, 0xBF, 0xC5, 0x2F, 0xB1, 0x3B, 0x5E, 0x8B,
            0x33, 0xE2, 0xB4, 0x68, 0x15, 0x2D, 0x22, 0x27, 0xB2, 0x82, 0xEC, 0xC8, 0x8D, 0x96, 0xD1, 0x3A,
            0x4E, 0x8F, 0x33, 0xE3, 0xF5, 0xD8, 0x13, 0xBF, 0xC6, 0xEF, 0xD1, 0x50, 0x4B, 0xAD, 0x4D, 0xB2,
            0xC1, 0x26, 0x17, 0xBA, 0xD4, 0x8D, 0x4E, 0xF8, 0x58, 0xB6, 0xD2, 0x2A, 0x6A, 0xA8, 0xB9, 0x1E,
            0x06, 0x18, 0x67, 0x91, 0x2D, 0x16, 0x68, 0xAC, 0x87, 0x5E, 0x26, 0x38, 0xD5, 0xF9, 0xAE, 0xF7,
            0xAC, 0x63, 0x7E, 0x95, 0xAB, 0xAC, 0xCA, 0x85, 0x71, 0x2C, 0x30, 0xCC, 0x0C, 0x4B, 0xAC, 0x93,
            0xA9, 0xA4, 0xB2, 0xAA, 0xAA, 0xAD, 0xA1, 0xD6, 0x3A, 0x0A, 0xC5, 0x55, 0x44, 0x86, 0x3C, 0xA5,
            0xA4, 0xE9, 0xA4, 0x8D, 0x46, 0xEA, 0x15, 0x56, 0xC6, 0x56, 0x2B, 0x2D, 0x35, 0xD9, 0x48, 0x03,
            0x35, 0x51, 0x47, 0x9E, 0x6F, 0xBC, 0xE1, 0xB0, 0x7B, 0xDC, 0x61, 0xBB, 0xA9, 0x86, 0xEA, 0xA0,
            0x8D, 0xF7, 0xE2, 0x8E, 0xF8, 0x49, 0x35, 0x3F, 0xF8, 0xC2, 0x23, 0xEE, 0xB2, 0xD3, 0x59, 0x06,
            0xEB, 0xE4, 0xB3, 0x78, 0x27, 0x9E, 0x89, 0xDB, 0x62, 0x7D, 0xCC, 0x2C, 0xAC, 0x9A, 0xFB, 0x2C,
            0x76, 0x38, 0x39, 0x98, 0x9C, 0x91, 0x9C, 0x96, 0x7C, 0x97, 0xFA, 0x26, 0xF5, 0x44, 0xEA, 0xB1,
            0xD4, 0xDA, 0x58, 0x1D, 0x47, 0x1D, 0xC7, 0x09, 0xC7, 0xAC, 0x89, 0x75, 0xF1, 0x78, 0xEA, 0xC9,
            0xD4, 0xB7, 0xA9, 0xEF, 0x53, 0xA7, 0x27, 0x67, 0x26, 0x87, 0x92, 0x23, 0xC9, 0x12, 0xF7, 0x17,
            0x56, 0xD9, 0xAC, 0xD8, 0x10, 0xB7, 0xC7, 0xB3, 0xF1, 0x6E, 0x7C, 0x1E, 0x9D, 0x0D, 0x71, 0xB6,
            0x5D, 0xEE, 0xF6, 0xA8, 0x2F, 0xFD, 0xA8, 0xBA, 0x9F, 0xDD, 0x19, 0xEF, 0x47, 0x5B, 0x1D, 0x0D,
            0x33, 0xCD, 0x0E, 0x77, 0xBA, 0xD7, 0x11, 0x6F, 0xFA, 0x56, 0xBE, 0xBA, 0x9A, 0x1A, 0x64, 0x94,
            0x29, 0x96, 0x59, 0x65, 0x5B, 0x61, 0x05, 0xD6, 0xD7, 0x58, 0x5B, 0x9D, 0xA5, 0x2B, 0x2D, 0x5F,
            0xA6, 0x90, 0xA5, 0x9A, 0x3C, 0xC5, 0xA4, 0x0A, 0x67, 0xA0, 0x49, 0x61, 0x45, 0x94, 0x29, 0x1C,
            0xFF, 0x54, 0x63, 0x0D, 0xD7, 0x41, 0x2D, 0x69, 0xDE, 0x72, 0xD8, 0x03, 0xAE, 0xB3, 0xD6, 0x68,
            0xC3, 0xA5, 0xF0, 0x58, 0xDC, 0x16, 0x63, 0xE3, 0x2A, 0xD7, 0x58, 0x6D, 0xA4, 0x34, 0x4F, 0xC4,
            0x1D, 0x85, 0xDB, 0xF8, 0x2D, 0x6E, 0x72, 0x8A, 0xF7, 0x52, 0xEF, 0xA4, 0x72, 0x22, 0x2B, 0x32,
            0x22, 0x2D, 0x52, 0x21, 0xBA, 0xE9, 0xA4, 0x8B, 0x0E, 0xDA, 0x69, 0x53, 0x58, 0x0D, 0xD5, 0x54,
            0x2A, 0x4C, 0x9E, 0xC2, 0x84, 0x54, 0x56, 0xBD, 0x70, 0xC5, 0xDB, 0x6A, 0xAF, 0xA3, 0xAE, 0x3A,
            0x2B, 0x10, 0x91, 0x44, 0x7A, 0x64, 0x46, 0x76, 0xE4, 0xC6, 0xBB, 0xA9, 0xF7, 0x53, 0xA7, 0xBA,
            0xD9, 0xAD, 0x85, 0x5B, 0xDC, 0x9D, 0xF1, 0x64, 0xA4, 0x1B, 0x65, 0x8D, 0x6B, 0x5D, 0x6D, 0x5C,
            0xDC, 0x1E, 0x8F, 0x47, 0x48, 0x8C, 0x30, 0xC6, 0x3A, 0xD7, 0x7B, 0xD0, 0x11, 0x6F, 0x4B, 0x57,
            0x5B, 0x47, 0x23, 0x8C, 0x33, 0xAD, 0x70, 0xFC, 0x65, 0x55, 0x54, 0x5D, 0xD3, 0xC2, 0xD1, 0x27,
            0x8A, 0xCB, 0x57, 0x5D, 0xB6, 0xB4, 0x7F, 0xFB, 0x8C, 0x92, 0x26, 0x4A, 0x41, 0x24, 0x99, 0xD2,
            0x20, 0x95, 0x2E, 0x83, 0x90, 0x92, 0x94, 0xEA, 0xA2, 0x00, 0x4A, 0x77, 0xD3, 0xB5, 0x04, 0x1D,
            0xF3, 0xEA, 0x59, 0x03, 0x95, 0xEB, 0x58, 0xE2, 0x64, 0x4A, 0x76, 0x10, 0x95, 0x16, 0xAB, 0x0B,
            0xF9, 0xAB, 0xD5, 0xAF, 0x50, 0x4E, 0xC5, 0xB5, 0x19, 0xB2, 0xA1, 0xED, 0x6C, 0xCB, 0xEA, 0xA5,
            0x99, 0x55, 0x6B, 0xA7, 0x0B, 0x61, 0xDE, 0x76, 0xC5, 0x9D, 0x4C, 0xE3, 0x91, 0x72, 0x6B, 0x9C,
            0xE3, 0x6C, 0x98, 0x51, 0xC2, 0xF9, 0xFE, 0x0F, 0x55, 0xAC, 0xA0, 0x7C, 0x9B, 0xA5, 0xE6, 0xC0,
            0xBA, 0x2C, 0x99, 0x8D, 0x72, 0x8C, 0x9A, 0x7E, 0x9E, 0x92, 0x50, 0xF3, 0x2C, 0xE7, 0x3A, 0x99,
            0xFA, 0x33, 0xA5, 0xCF, 0x2D, 0x66, 0x07, 0xD4, 0xBE, 0xC0, 0xAE, 0x44, 0x64, 0x48, 0x21, 0x51,
            0x41, 0x35, 0xD4, 0x04, 0x50, 0x51, 0x0D, 0x54, 0x57, 0xC5, 0x68, 0xD4, 0x57, 0xCA, 0x35, 0xA8,
            0x0F, 0xA0, 0xBC, 0xAB, 0xD0, 0x54, 0x51, 0xAA, 0xAA, 0x87, 0x31, 0xCA, 0x69, 0x82, 0xAB, 0x01,
            0x94, 0x56, 0x0F, 0xD7, 0xAA, 0x06, 0x12, 0x03, 0xAD, 0xC6, 0x0A, 0x00, 0xB5, 0xE5, 0x20, 0x5B,
            0x9E, 0x95, 0x28, 0x6E, 0xA7, 0x89, 0x41, 0xED, 0x00, 0x28, 0x69, 0x7C, 0x30, 0x45, 0x51, 0x2A,
            0xBB, 0x05, 0xEB, 0x9C, 0xA3, 0x7B, 0x50, 0x33, 0x00, 0xEA, 0x9A, 0x8A, 0x5E, 0xE1, 0x5F, 0xAC,
            0xBA, 0x14, 0x42, 0x2D, 0x59, 0xC8, 0x05, 0x30, 0xC8, 0x72, 0xAC, 0x51, 0xC9, 0x5A, 0xDC, 0xAA,
            0x8E, 0x9E, 0xC1, 0x34, 0x00, 0xE7, 0xAA, 0x11, 0xF4, 0x08, 0x45, 0xC8, 0x57, 0x0C, 0xAB, 0x94,
            0x30, 0x19, 0x13, 0x02, 0x60, 0x97, 0x5A, 0xC1, 0xA4, 0x48, 0x44, 0x4A, 0x0A, 0x89, 0x6A, 0x4A,
            0xA1, 0x2C, 0x80, 0xEA, 0xCA, 0xA0, 0xB4, 0x4A, 0x5A, 0xA0, 0x32, 0x66, 0xE3, 0x71, 0x00, 0x89,
            0x91, 0xD8, 0xA2, 0x28, 0x95, 0x55, 0x42, 0x4B, 0x29, 0x9B, 0x31, 0x0A, 0x40, 0x78, 0x0C, 0x73,
            0x54, 0x31, 0x13, 0x73, 0x34, 0x72, 0x51, 0x70, 0x69, 0x00, 0x54, 0xB4, 0x1E, 0x9B, 0xA4, 0xF9,
            0x0D, 0xEB, 0x0C, 0xD7, 0x29, 0xE1, 0xC7, 0x00, 0x58, 0xA5, 0x43, 0xC2, 0x9B, 0x8A, 0x92, 0x69,
            0x2E, 0x4E, 0x8D, 0x2B, 0xE2, 0xDF, 0x5E, 0xD2, 0x00, 0x6B, 0xBC, 0x85, 0x9F, 0xC3, 0xBF, 0x58,
            0x55, 0xB3, 0x31, 0x4B, 0x05, 0x1B, 0xB1, 0x01, 0x40, 0x63, 0x97, 0x04, 0x17, 0x47, 0x86, 0x53,
            0x82, 0x79, 0x56, 0xFB, 0x29, 0x78, 0x1B, 0xC0, 0x95, 0xF1, 0x6F, 0x2F, 0x7F, 0x45, 0x48, 0xB7,
            0x16, 0xBF, 0x5B, 0xE9, 0x0D, 0x74, 0x4C, 0x00, 0x46, 0xF8, 0x21, 0xE8, 0x9C, 0x48, 0x13, 0xDD,
            0x91, 0xCA, 0x93, 0x9F, 0xA0, 0x4C, 0x4A, 0x76, 0x79, 0x95, 0x72, 0xBA, 0x35, 0xD1, 0x3C, 0x8A,
            0x97, 0xE8, 0x50, 0x63, 0xBD, 0x4D, 0xB5, 0x3B, 0x03, 0x94, 0xEC, 0x54, 0x6B, 0xA3, 0x0D, 0x35,
            0x3B, 0x56, 0x2E, 0xA6, 0x99, 0xA6, 0x05, 0xB9, 0x94, 0xCB, 0x92, 0x94, 0x15, 0xDD, 0x15, 0xCF,
            0xAB, 0xD0, 0x49, 0xE7, 0x8A, 0xF9, 0x65, 0xBA, 0x65, 0x55, 0x51, 0x39, 0x33, 0x4A, 0xA5, 0x1A,
            0xAC, 0xB7, 0xA9, 0x7A, 0x7A, 0xA3, 0x0A, 0x2B, 0x1B, 0x69, 0xB8, 0x22, 0x1F, 0xA0, 0x71, 0xDE,
            0xF2, 0x06, 0x1A, 0xAF, 0xAA, 0x58, 0x3A, 0xAD, 0xDA, 0x46, 0x1B, 0x1A, 0x26, 0x65, 0x65, 0x54,
            0x52, 0x35, 0xBB, 0x40, 0x77, 0xE9, 0x19, 0xA5, 0xB2, 0x64, 0x97, 0xCE, 0x4C, 0x2B, 0xD3, 0x6D,
            0xA1, 0x25, 0x5D, 0xF3, 0x33, 0x3A, 0x65, 0xA4, 0x44, 0x7A, 0xC7, 0x54, 0x85, 0xA3, 0x8D, 0x34,
            0x3C, 0xB1, 0x00, 0x20, 0x99, 0x7F, 0xBC, 0x81, 0xC6, 0xC7, 0x2A, 0x66, 0x76, 0x48, 0x23, 0xC9,
            0xEC, 0x9C, 0x9E, 0xD7, 0x65, 0xB1, 0x45, 0x05, 0x65, 0x93, 0xEE, 0xC8, 0x91, 0xA3, 0x0D, 0xDA,
            0xCA, 0x95, 0x2B, 0x4B, 0x15, 0xAD, 0x1C, 0xC6, 0x31, 0x6D, 0x55, 0x97, 0xA5, 0x9A, 0x4E, 0x16,
            0x63, 0x96, 0x8E, 0x5A, 0x6A, 0x65, 0xA9, 0xE9, 0x36, 0x26, 0x6C, 0x48, 0x1E, 0x8D, 0x43, 0x4E,
            0x46, 0x6B, 0x07, 0x3D, 0x12, 0xEB, 0x13, 0x36, 0x25, 0x33, 0x2C, 0x93, 0xAD, 0x85, 0x0E, 0x66,
            0x62, 0x89, 0xCE, 0xAA, 0xCB, 0x56, 0x4D, 0x1B, 0x47, 0x71, 0x44, 0x6B, 0x55, 0x95, 0x4D, 0x23,
            0x00, 0xF2, 0x94, 0x30, 0x55, 0x03, 0x34, 0x34, 0x4D, 0x49, 0xF9, 0x4E, 0xB6, 0xD6, 0x52, 0xDD,
            0xA4, 0xA1, 0xA2, 0x3E, 0x36, 0x29, 0xEB, 0x64, 0x03, 0xF5, 0x57, 0xCA, 0x2B, 0x78, 0x53, 0x6D,
            0x63, 0x8C, 0x72, 0xB2, 0x2C, 0x79, 0xF6, 0xBB, 0x02, 0x97, 0x7B, 0x57, 0x63, 0x95, 0x01, 0x9B,
            0x4D, 0xD6, 0xC1, 0x2F, 0x52, 0x76, 0xBB, 0xC4, 0x64, 0x2C, 0xB2, 0xCB, 0x21, 0x25, 0xFD, 0xAE,
            0xAB, 0x19, 0x56, 0x1B, 0xAB, 0x1D, 0x5E, 0xF2, 0x37, 0xE3, 0xBD, 0x15, 0x94, 0x34, 0xCD, 0x0E,
            0xFB, 0x14, 0xD7, 0xD9, 0x04, 0xDD, 0x95, 0x2B, 0xBC, 0x11, 0xFD, 0x45, 0x77, 0x6F, 0xC4, 0x05,
            0xC1, 0x8E, 0x28, 0xAE, 0x97, 0x53, 0x3D, 0xEB, 0x6D, 0xB9, 0xBE, 0xF2, 0x94, 0x7F, 0x98, 0xA8,
            0x8E, 0x97, 0xE2, 0xBC, 0x98, 0x1F, 0x2C, 0x8A, 0x5D, 0xF1, 0x6A, 0xD4, 0xB7, 0xC0, 0xC5, 0x9E,
            0x57, 0x94, 0xAF, 0x3D, 0xE7, 0x22, 0xF3, 0xD5, 0xF3, 0x4A, 0xEC, 0x8C, 0x85, 0xC1, 0x82, 0x38,
            0x3F, 0x5E, 0x8E, 0xBA, 0x26, 0xF9, 0xA7, 0xA7, 0xF5, 0x90, 0xE3, 0x2D, 0xCF, 0x38, 0x45, 0x4F,
            0xC5, 0x6C, 0x0F, 0x2E, 0x8C, 0x37, 0xA3, 0x87, 0xBF, 0x16, 0xDE, 0x80, 0xCA, 0x5B, 0x63, 0xBC,
            0x4E, 0x8A, 0xD9, 0x6B, 0xBB, 0xA9, 0x4A, 0xE0, 0xED, 0x98, 0xE0, 0xEF, 0x5E, 0x16, 0xDA, 0x1B,
            0x67, 0x8B, 0xE9, 0xBA, 0xF8, 0x4D, 0x09, 0x07, 0xED, 0xB4, 0x10, 0x53, 0x5C, 0x6A, 0x8F, 0xC4,
            0xAF, 0x3A, 0x9A, 0x02, 0xA0, 0x92, 0x46, 0xDE, 0x71, 0x19, 0xAE, 0x74, 0x40, 0xBE, 0x6C, 0x27,
            0x1B, 0x69, 0xB4, 0x5A, 0xDE, 0xC0, 0xAB, 0x4A, 0x1B, 0x60, 0x90, 0x93, 0x95, 0xB1, 0x51, 0x6F,
            0x15, 0x90, 0xAE, 0xC0, 0x32, 0xEB, 0x00, 0x89, 0x3C, 0xE3, 0x31, 0x57, 0x17, 0xFB, 0x6D, 0xC6,
            0x16, 0x07, 0x74, 0x35, 0x4F, 0x98, 0x20, 0x5F, 0xCA, 0x6C, 0xED, 0x1C, 0x36, 0x58, 0x15, 0x8F,
            0x68, 0x82, 0xF6, 0x9E, 0xD6, 0xD0, 0x20, 0xEF, 0xEB, 0x6C, 0x81, 0xDE, 0x9A, 0xF9, 0xC9, 0x39,
            0x6A, 0xF8, 0xC1, 0x29, 0x7E, 0x09, 0xDE, 0x8F, 0x6D, 0xBE, 0x55, 0xDB, 0xCD, 0x7E, 0xD5, 0xD4,
            0x77, 0x8E, 0xBA, 0x4C, 0x37, 0x5F, 0xB8, 0x47, 0x3D, 0xA7, 0x04, 0x7F, 0x8F, 0xE6, 0xEE, 0xF6,
            0xA6, 0xAE, 0x6E, 0x75, 0xC8, 0xE8, 0xC2, 0x15, 0xFC, 0xC4, 0x43, 0x46, 0x7B, 0x26, 0xB2, 0x82,
            0xDC, 0x78, 0x3A, 0x16, 0xB8, 0xDF, 0x09, 0xF9, 0xFA, 0xA9, 0x27, 0xCB, 0x3B, 0x76, 0x1A, 0xEB,
            0x68, 0xF4, 0x8C, 0x85, 0x38, 0x5B, 0xED, 0x38, 0x11, 0x83, 0x5C, 0xEB, 0x63, 0xB9, 0x1E, 0x73,
            0x85, 0x85, 0x6A, 0xB9, 0x21, 0xBA, 0xC7, 0x39, 0x5E, 0x48, 0xB8, 0x36, 0x19, 0xA4, 0x66, 0xFC,
            0x33, 0x32, 0xAD, 0x70, 0xB5, 0x1A, 0xD2, 0x5C, 0x17, 0xAB, 0xE3, 0x1D, 0xF3, 0x5D, 0x95, 0x7C,
            0x96, 0xE2, 0xD3, 0xD4, 0xF3, 0xC9, 0x00, 0xEF, 0xFB, 0x6B, 0xBC, 0x1E, 0xBF, 0x87, 0x22, 0xD4,
            0xF4, 0x5B, 0xBC, 0x16, 0x7F, 0x89, 0xF7, 0xF4, 0xF7, 0x5C, 0xF2, 0x49, 0x8A, 0xCF, 0x53, 0x57,
            0x27, 0x0B, 0xBC, 0x6B, 0x4D, 0x5C, 0x1F, 0xE9, 0x1E, 0x77, 0x95, 0xE5, 0x32, 0xFC, 0x23, 0x6A,
            0xC4, 0x40, 0xD7, 0x24, 0xBC, 0x98, 0x9C, 0xAB, 0x47, 0xDC, 0x18, 0xB5, 0x2D, 0x72, 0xA5, 0xFA,
            0x72, 0x7C, 0xE4, 0x1A, 0x03, 0x1D, 0x8F, 0x5A, 0x71, 0x16, 0x16, 0xE9, 0x15, 0xC7, 0x62, 0x9C,
            0x5D, 0xDE, 0x95, 0x6D, 0x8C, 0xBE, 0xF2, 0x1C, 0x77, 0x9F, 0xF9, 0x9E, 0x8A, 0x9C, 0x20, 0x3B,
            0x9E, 0x8D, 0x31, 0x1E, 0xF6, 0xA9, 0xF2, 0x7A, 0xF8, 0xDE, 0x41, 0xB7, 0xE8, 0xE2, 0x0D, 0x77,
            0x69, 0xE6, 0x6F, 0xC1, 0xA9, 0x51, 0xDF, 0xBD, 0xBE, 0x54, 0xE0, 0x72, 0xC7, 0xF4, 0xD1, 0xC4,
            0x2F, 0x6E, 0x52, 0xCB, 0x37, 0xB6, 0x7A, 0x2F, 0xF8, 0x35, 0x4E, 0xF5, 0xA3, 0x9A, 0xCE, 0xF5,
            0xB3, 0xE6, 0x12, 0xF3, 0x75, 0xF2, 0x9E, 0x81, 0x1A, 0x78, 0x4A, 0x3B, 0x34, 0xF5, 0xA8, 0xAA,
            0x86, 0x38, 0xA2, 0xBD, 0x39, 0x52, 0xBA, 0xA9, 0x60, 0xBA, 0xA1, 0x8E, 0x1A, 0xA8, 0x45, 0xD0,
            0x32, 0x06, 0x39, 0x66, 0x98, 0x19, 0x2A, 0x2A, 0x90, 0xD2, 0xC4, 0x5A, 0x3D, 0xB5, 0xF1, 0x8A,
            0x94, 0x0F, 0xF0, 0xAA, 0xF0, 0xBA, 0xF6, 0xFA, 0xD8, 0xA4, 0xB9, 0x72, 0x56, 0x1A, 0xA9, 0x92,
            0x37, 0xFC, 0xC1, 0x45, 0x51, 0x0D, 0x55, 0x5D, 0x1A, 0x7F, 0x2E, 0x5C, 0xBD, 0x31, 0x36, 0x18,
            0xAE, 0x8B, 0x34, 0x4F, 0xB9, 0x40, 0x31, 0x1F, 0x19, 0x98, 0x30, 0x2C, 0xF9, 0xD4, 0x81, 0x38,
            0xDF, 0xAD, 0x12, 0x05, 0xFA, 0xAA, 0x67, 0xBF, 0x73, 0xF4, 0x35, 0x31, 0xAE, 0x4B, 0xB2, 0x82,
            0x92, 0xB1, 0x2B, 0x69, 0x1B, 0x1D, 0x9D, 0xED, 0x90, 0x96, 0xF6, 0x7A, 0xC1, 0x4A, 0xCF, 0x44,
            0xBB, 0x38, 0xCB, 0x1D, 0xA9, 0xB4, 0x20, 0x89, 0xD2, 0x71, 0xA6, 0xD6, 0xB1, 0x27, 0x56, 0x78,
            0x5E, 0x37, 0x77, 0xC5, 0xDF, 0xE2, 0x25, 0x67, 0x24, 0xB7, 0xA5, 0x32, 0xE2, 0x2B, 0x7C, 0x2E,
            0xA2, 0x6C, 0xEC, 0x48, 0x5E, 0xF4, 0xCF, 0xB8, 0x37, 0x3E, 0x73, 0x8E, 0xD3, 0x92, 0xFE, 0x49,
            0x4E, 0x7C, 0xE3, 0x0B, 0x1F, 0xE1, 0x43, 0x9F, 0xFA, 0x5E, 0xF1, 0x18, 0x92, 0xDC, 0x98, 0x14,
            0x9D, 0xFF, 0xCF, 0x3D, 0xE7, 0x86, 0x64, 0x70, 0x52, 0x2C, 0xBE, 0xF3, 0x89, 0x0F, 0xF0, 0xB1,
            0x2F, 0x7D, 0x2B, 0x37, 0x06, 0x24, 0xA7, 0x27, 0xE7, 0x2A, 0x70, 0x4F, 0xFC, 0x23, 0x5E, 0xB0,
            0x3D, 0x29, 0x13, 0xE2, 0x33, 0x7C, 0x2D, 0x33, 0x6E, 0x4F, 0x9D, 0x99, 0xBC, 0xEC, 0xEF, 0x71,
            0x77, 0xEC, 0xF3, 0x9C, 0xE5, 0x76, 0x47, 0xAB, 0x38, 0x43, 0xA9, 0x48, 0x05, 0xE9, 0x71, 0x67,
            0xEA, 0x6C, 0xED, 0xE3, 0xD9, 0x58, 0xE5, 0x45, 0xFD, 0xB4, 0x70, 0xD0, 0x59, 0x3A, 0x68, 0x13,
            0x3B, 0x93, 0x12, 0x41, 0x76, 0x5C, 0x9F, 0x4C, 0x8A, 0x7E, 0xCE, 0x75, 0x40, 0x7D, 0x23, 0x74,
            0x93, 0x72, 0x8B, 0xF3, 0xEC, 0x8F, 0x4F, 0x0C, 0x4D, 0x18, 0x94, 0x7C, 0xAC, 0xB8, 0x0B, 0x3D,
            0x2D, 0x5D, 0x57, 0xE5, 0xAD, 0x37, 0xBA, 0xB0, 0x82, 0xFE, 0xE4, 0x92, 0xA8, 0x82, 0xEA, 0x2E,
            0x8E, 0x3F, 0x7A, 0x53, 0x65, 0xA3, 0xAC, 0x92, 0x68, 0x56, 0x98, 0xFC, 0x76, 0x5E, 0xC3, 0x2B,
            0xF8, 0x50, 0xE2, 0x55, 0x6D, 0xF5, 0xB2, 0x4E, 0x53, 0x39, 0xCA, 0x68, 0x61, 0xA9, 0x3A, 0x56,
            0xFB, 0xC4, 0x56, 0x6C, 0xF3, 0xA9, 0x35, 0xEA, 0x5A, 0xA6, 0xA5, 0xB2, 0x4A, 0xE9, 0x22, 0xCF,
            0x44, 0x29, 0x7D, 0x5D, 0x61, 0x33, 0x36, 0x78, 0xD7, 0x10, 0x99, 0xE6, 0xA8, 0xAC, 0x40, 0x33,
            0x15, 0xAC, 0x54, 0xC9, 0x7E, 0xCF, 0xC4, 0x5D, 0xC9, 0x5C, 0x2C, 0x72, 0x6F, 0x72, 0x28, 0xF6,
            0xA9, 0x69, 0x8D, 0xF2, 0x16, 0xEB, 0xA6, 0x9A, 0x97, 0xF4, 0xF6, 0x95, 0x3F, 0x99, 0x8C, 0x69,
            0x4E, 0xF5, 0xAD, 0x96, 0x5E, 0x55, 0xD1, 0x04, 0x55, 0x7C, 0xE6, 0x35, 0x75, 0x3C, 0x16, 0xFF,
            0xB0, 0x54, 0x7F, 0x0C, 0xB1, 0xC4, 0xE9, 0xBE, 0xD7, 0xDA, 0x1E, 0x61, 0xB9, 0x06, 0x9E, 0x88,
            0x2F, 0x9C, 0x61, 0xB5, 0xD1, 0xBA, 0xA3, 0x57, 0xE1, 0xB8, 0x2E, 0xF6, 0xB9, 0xA7, 0xA3, 0xB1,
            0xF7, 0x0C, 0xF5, 0x37, 0x7F, 0x30, 0xDF, 0x78, 0x7D, 0x35, 0x42, 0x43, 0x7D, 0x8C, 0x30, 0xC7,
            0x5F, 0x5D, 0xEA, 0x72, 0x1B, 0xAD, 0x35, 0xDD, 0x58, 0x43, 0x35, 0x51, 0x47, 0x2D, 0xD4, 0x54,
            0x5F, 0x73, 0x83, 0x4C, 0x32, 0xCB, 0x0A, 0x45, 0xD9, 0x64, 0xB9, 0x99, 0x26, 0x1A, 0xA8, 0x99,
            0x7A, 0x6A, 0xA0, 0xB6, 0xBA, 0x9A, 0x1A, 0x66, 0x9C, 0x19, 0xD6, 0x79, 0xDF, 0x65, 0x2E, 0xF1,
            0x17, 0xB3, 0x0D, 0xD7, 0x5B, 0x03, 0x34, 0xD6, 0xCF, 0x04, 0x0B, 0xFC, 0xD1, 0xDF, 0x0D, 0xB3,
            0x42, 0x23, 0x4F, 0xC5, 0x67, 0x2E, 0x2A, 0xCC, 0x49, 0x4F, 0xF4, 0x30, 0xC6, 0x1A, 0x67, 0xFA,
            0xD2, 0x93, 0xD1, 0x50, 0x55, 0xEC, 0xD6, 0xCA, 0x77, 0x4E, 0xB3, 0xD8, 0x60, 0x0C, 0xB0, 0xCC,
            0x3F, 0x3D, 0x1E, 0x75, 0xBD, 0xEE, 0x73, 0x4B, 0x8C, 0x57, 0xC1, 0x2B, 0x5A, 0xF8, 0xC6, 0x29,
            0xA6, 0x62, 0x8A, 0x3F, 0xFB, 0x5A, 0x1F, 0x2F, 0xAB, 0xAE, 0xA0, 0x30, 0x81, 0xAB, 0xD5, 0xB0,
            0xD7, 0xC1, 0xB8, 0x27, 0x59, 0x88, 0x79, 0xEE, 0x4E, 0x9E, 0x8D, 0x03, 0x2A, 0x5B, 0xA5, 0xA2,
            0xD2, 0xBA, 0xA9, 0x64, 0xB6, 0x0C, 0x83, 0xBD, 0x63, 0x3D, 0xB6, 0xB8, 0x52, 0x3F, 0x89, 0x49,
            0xF2, 0x75, 0x25, 0x4D, 0xD4, 0x90, 0x5F, 0xA1, 0x4C, 0x89, 0xFF, 0xC1, 0x92, 0x39, 0xC0, 0x68,
            0xCC, 0x35, 0x51, 0xF8, 0x4C, 0xF1, 0xDA, 0x36, 0xD6, 0xB6, 0x6D, 0xDB, 0xB6, 0x6D, 0x2B, 0x36,
            0x7F, 0x7C, 0xB6, 0x6D, 0xDB, 0xB6, 0x6D, 0xDB, 0x46, 0xF7, 0x66, 0xE3, 0xB4, 0xE3, 0x49, 0x4E,
            0x6E, 0x9E, 0x91, 0xE5, 0x64, 0x25, 0x41, 0xF0, 0xB9, 0x2C, 0x06, 0x8D, 0x00, 0x51, 0x6B, 0xB4,
            0xBA, 0xFD, 0x22, 0x25, 0x67, 0xE7, 0xCA, 0xF5, 0x66, 0xBB, 0x64, 0xA2, 0x14, 0x20, 0xFD, 0xD3,
            0xC8, 0x1C, 0x36, 0x9D, 0x90, 0x93, 0x15, 0x12, 0x40, 0x30, 0x34, 0x3B, 0x57, 0xD4, 0xDB, 0x9D,
            0x72, 0xAD, 0x64, 0x49, 0xA2, 0x64, 0x02, 0x8D, 0x42, 0xF0, 0xD9, 0x2C, 0x32, 0x8D, 0x90, 0xE5,
            0xDB, 0x58, 0xCB, 0xC9, 0x42, 0x76, 0xEE, 0xFA, 0xA6, 0x3F, 0x5B, 0xD4, 0xCA, 0xAD, 0x76, 0xBF,
            0xA8, 0xD4, 0x22, 0x00, 0x4E, 0xA7, 0x52, 0x70, 0x2E, 0x1D, 0x87, 0x24, 0xC7, 0x44, 0x46, 0xDA,
            0xE3, 0x8F, 0xE2, 0xB1, 0x27, 0xD2, 0x33, 0x27, 0x9D, 0xC9, 0xC4, 0xEB, 0xDD, 0xBC, 0x52, 0xAD,
            0x67, 0x4F, 0x3C, 0xA4, 0x27, 0xC5, 0x44, 0x85, 0x05, 0x1C, 0x3A, 0xCD, 0xC1, 0xDE, 0xCA, 0xD2,
            0xD4, 0x40, 0x9F, 0xA0, 0x53, 0x20, 0x2F, 0x27, 0x23, 0x25, 0x2E, 0x22, 0xC4, 0x25, 0xC5, 0x17,
            0x20, 0x4A, 0x11, 0xDD, 0xA1, 0x91, 0xF1, 0xA9, 0x99, 0xB9, 0xF9, 0xA4, 0xD4, 0x8B, 0xFD, 0x83,
            0xD3, 0xCB, 0xAB, 0xFB, 0x87, 0x5A, 0xBD, 0x33, 0x18, 0x1E, 0x1D, 0x9B, 0x2C, 0x85, 0xB0, 0xE8,
            0x14, 0x02, 0x57, 0x90, 0x97, 0x95, 0x96, 0x14, 0x13, 0xE6, 0x72, 0xE8, 0xB8, 0x94, 0x8C, 0xB8,
            0x88, 0x80, 0x4D, 0x83, 0x8D, 0xB5, 0x81, 0xBE, 0x8A, 0xB2, 0x98, 0x28, 0x44, 0xC7, 0x96, 0x57,
            0xF6, 0x0F, 0xAE, 0x6F, 0x92, 0xD6, 0x1E, 0x8C, 0x8C, 0xCF, 0x4C, 0xE5, 0xF5, 0x4E, 0x77, 0x78,
            0x6C, 0x72, 0x7A, 0x76, 0x7E, 0x21, 0x2F, 0x2A, 0xF5, 0x28, 0x02, 0x3C, 0x0E, 0x8B, 0x41, 0x2A,
            0xB7, 0x20, 0x23, 0x21, 0x2E, 0xCC, 0xA3, 0x53, 0xF8, 0x5C, 0x9A, 0x9D, 0x99, 0xA9, 0xBA, 0x14,
            0x9B, 0xE5, 0xFB, 0x6F, 0xCF, 0x3E, 0x73, 0x64, 0x08, 0xC3, 0xA3, 0x67, 0x9D, 0xF3, 0xDD, 0x0F,
            0x56, 0x7B, 0x6A, 0xFD, 0xF4, 0xEC, 0xAE, 0xD6, 0xED, 0x57, 0xEA, 0xBD, 0xE1, 0xF1, 0x89, 0x99,
            0x85, 0x52, 0x23, 0x46, 0xAB, 0xD3, 0xCB, 0x28, 0x1F, 0x07, 0x0F, 0x5C, 0x8C, 0x65, 0xE8, 0xA0,
            0x62, 0x6A, 0x9B, 0xC2, 0x58, 0x56, 0x00, 0x06, 0xEC, 0x00, 0xD8, 0xC2, 0x10, 0x9A, 0x10, 0x06,
            0x19, 0x1E, 0x96, 0x54, 0xF2, 0x42, 0x34, 0x30, 0x26, 0xD9, 0x40, 0x75, 0x74, 0x3A, 0x4E, 0x05,
            0x70, 0x1A, 0xCE, 0x40, 0x3D, 0x35, 0xD2, 0x31, 0x8B, 0x6C, 0xC4, 0x45, 0x78, 0x08, 0x8F, 0x40,
            0x8E, 0x70, 0x34, 0x63, 0x18, 0xDB, 0x20, 0xEC, 0xC2, 0x88, 0x20, 0x63, 0x4C, 0xA9, 0x28, 0x04,
            0x2F, 0x59, 0xE9, 0x19, 0x63, 0x70, 0xC3, 0xCB, 0x78, 0x25, 0x70, 0x84, 0xB9, 0x89, 0x91, 0xBE,
            0x8E, 0xA6, 0x96, 0x86, 0xAA, 0x82, 0x8C, 0xB4, 0x98, 0x08, 0x9F, 0x4D, 0x9A, 0xE6, 0xCF, 0x3F,
            0x7E, 0xFD, 0xE5, 0xFB, 0xEF, 0xBE, 0xFE, 0xFC, 0xB3, 0x77, 0xDF, 0x79, 0xFD, 0xB5, 0x9A, 0x80,
            0xC7, 0x66, 0x50, 0x70, 0x07, 0x7B, 0x5B, 0x6B, 0x2B, 0x0B, 0x33, 0x63, 0x43, 0x3D, 0x6D, 0x75,
            0x35, 0x15, 0x65, 0x79, 0x29, 0x49, 0x51, 0x61, 0x1E, 0x8B, 0x46, 0xC5, 0x81, 0x57, 0x6B, 0xAD,
            0xDE, 0xF0, 0xE8, 0xE4, 0xD4, 0xFC, 0xF2, 0xCA, 0xDA, 0xFA, 0xF6, 0xDE, 0xE1, 0xF1, 0xD9, 0xC5,
            0xD5, 0xF5, 0xED, 0xFD, 0x43, 0x5E, 0x69, 0xB4, 0x7B, 0x83, 0xDA, 0xEB, 0x6E, 0xB8, 0xEB, 0x9E,
            0xE7, 0x5E, 0x78, 0xE3, 0xBD, 0x0F, 0xBE, 0xFA, 0xE6, 0xA7, 0x5F, 0xA4, 0x7D, 0xD8, 0xFD, 0x91,
            0xB1, 0xE9, 0x99, 0x85, 0xD5, 0x8D, 0xAD, 0xCD, 0x9D, 0xFD, 0xA3, 0x93, 0x38, 0x42, 0x4C, 0x98,
            0xC7, 0x61, 0xD2, 0xA9, 0x64, 0x52, 0x92, 0x9D, 0x8D, 0x95, 0xA5, 0x99, 0xA9, 0x91, 0xBE, 0x9E,
            0x96, 0x86, 0x8A, 0x92, 0xBC, 0xB4, 0x98, 0xA8, 0x80, 0xC9, 0xA0, 0x98, 0x58, 0x9B, 0x1B, 0x1B,
            0xE8, 0x6A, 0x2A, 0x2B, 0xCA, 0x88, 0x0B, 0x71, 0xA9, 0x38, 0x7C, 0xFF, 0xED, 0xDB, 0x6F, 0xDE,
            0x7F, 0xEF, 0xD5, 0x57, 0x9E, 0x7E, 0xEA, 0xC1, 0xDE, 0x40, 0x5F, 0x4A, 0x12, 0x92, 0x53, 0xFB,
            0x07, 0xF7, 0x0F, 0x4F, 0x3B, 0xE3, 0xAA, 0x6B, 0xEE, 0x7B, 0xE0, 0xAD, 0x77, 0xBE, 0xFB, 0x81,
            0x78, 0xB5, 0x3B, 0x34, 0x3E, 0xB3, 0xB8, 0xBC, 0xB9, 0x7B, 0x70, 0x7C, 0x7E, 0x7D, 0x52, 0x69,
            0x34, 0x07, 0xA3, 0x63, 0xD3, 0xF3, 0x4B, 0x2B, 0x1B, 0x5B, 0x7B, 0xFB, 0x47, 0xA7, 0x67, 0x97,
            0x57, 0x37, 0x77, 0xA5, 0x02, 0xE5, 0x6A, 0xBD, 0xD9, 0xE9, 0x0D, 0xE7, 0x8F, 0xC0, 0xA3, 0x80,
            0xF1, 0xB2, 0x24, 0xC4, 0x21, 0x8A, 0x9D, 0xDA, 0x3C, 0xB0, 0xC1, 0xC2, 0xF6, 0x22, 0x00, 0x4C,
            0x29, 0x16, 0x30, 0x87, 0x31, 0x0C, 0x30, 0xBD, 0xA8, 0x63, 0xAA, 0x99, 0xC4, 0x8E, 0x4F, 0x26,
            0x08, 0xC8, 0x63, 0xBB, 0x0B, 0x63, 0x9B, 0xFB, 0x1E, 0xDF, 0xE2, 0x53, 0x3C, 0x8D, 0xDB, 0x71,
            0x2B, 0x2E, 0x95, 0xF4, 0x67, 0x86, 0xD9, 0xA7, 0x41, 0x07, 0x8D, 0xA4, 0xD3, 0x2F, 0xD2, 0xE9,
            0x74, 0x2A, 0x75, 0x50, 0x1B, 0xF9, 0xC8, 0x43, 0xCF, 0xE3, 0x59, 0x16, 0x17, 0x98, 0xC7, 0x22,
            0x9E, 0xC3, 0x0B, 0xF0, 0x92, 0x9F, 0xDA, 0xA9, 0x93, 0x4E, 0xA3, 0x33, 0xE8, 0x25, 0x7A, 0x85,
            0xB4, 0xD0, 0xB3, 0x93, 0x4C, 0x23, 0x66, 0x25, 0xCD, 0xB8, 0x0C, 0xB7, 0xE1, 0x0E, 0x3C, 0x23,
            0xE9, 0xF4, 0x77, 0xF8, 0x81, 0x6D, 0x37, 0x9C, 0xED, 0x36, 0x1F, 0x22, 0xCC, 0xEC, 0xE8, 0x95,
            0x8C, 0x4C, 0x94, 0x33, 0xFB, 0x63, 0xAA, 0x34, 0xCE, 0xE2, 0x6E, 0x62, 0x17, 0x04, 0x91, 0xED,
            0xDF, 0x0A, 0x3B, 0xBC, 0xCC, 0x2F, 0x1A, 0xF1, 0xEC, 0xDC, 0x93, 0x8D, 0x42, 0x48, 0x23, 0xD0,
            0x9E, 0xB4, 0x9A, 0x83, 0x0C, 0xA4, 0x9C, 0x0C, 0x22, 0x02, 0x21, 0xF0, 0xC1, 0x71, 0x02, 0x5C,
            0x0F, 0xB0, 0x83, 0x25, 0xCC, 0xB0, 0x11, 0xB4, 0x31, 0x9C, 0x9A, 0xC5, 0xC0, 0xAB, 0x0A, 0xBF,
            0xE2, 0x63, 0x28, 0xF0, 0x3B, 0xBE, 0xC5, 0xF3, 0xAC, 0xED, 0xFF, 0x4A, 0xA2, 0xB7, 0x86, 0x12,
            0xA4, 0xE0, 0x63, 0x7A, 0x9C, 0x1E, 0xA5, 0xF3, 0x29, 0x81, 0x74, 0xA4, 0xA1, 0x2F, 0x25, 0x99,
            0x1F, 0xC1, 0x10, 0x1E, 0xE7, 0x1F, 0xE5, 0x4B, 0xF8, 0x22, 0xBE, 0x87, 0xEB, 0xE2, 0xDE, 0xA6,
            0x37, 0x19, 0x7E, 0x03, 0xC3, 0x69, 0x6F, 0xD1, 0x3B, 0xD4, 0xCD, 0xF5, 0x72, 0xC5, 0x7C, 0x29,
            0xFF, 0x18, 0xFF, 0x04, 0x3F, 0x8C, 0x51, 0x49, 0xD2, 0xBE, 0x82, 0x96, 0xF4, 0x94, 0x48, 0x17,
            0xD0, 0x63, 0xF4, 0x04, 0x7D, 0x42, 0xA9, 0x28, 0xC5, 0xBA, 0x24, 0xE2, 0xFF, 0x63, 0xE3, 0x78,
            0x01, 0xDF, 0xE1, 0x0F, 0x28, 0xF1, 0x09, 0x7E, 0x83, 0x9A, 0x41, 0xD5, 0x6C, 0x86, 0x5F, 0xDB,
            0xD9, 0x08, 0x66, 0xB1, 0x8C, 0x5D, 0x1C, 0x82, 0xC1, 0x55, 0x86, 0xD4, 0x42, 0x11, 0x79, 0xD2,
            0x7C, 0x2A, 0x32, 0x91, 0x7B, 0x32, 0x1A, 0x55, 0x0A, 0x64, 0x12, 0x66, 0x23, 0x01, 0xE0, 0xC1,
            0x91, 0x02, 0x04, 0x41, 0xFA, 0xCA, 0x13, 0x19, 0x40, 0x24, 0xE8, 0xF4, 0x71, 0x3D, 0xFD, 0xE8,
            0xEB, 0x4D, 0xB4, 0x5A, 0x64, 0xA0, 0x00, 0x20, 0xCA, 0x35, 0x02, 0x27, 0xA9, 0x81, 0x21, 0x34,
            0x35, 0x63, 0x61, 0x68, 0x7C, 0x64, 0x78, 0x74, 0x6C, 0x71, 0x7E, 0x6E, 0x76, 0x66, 0x6A, 0xBA,
            0xBC, 0x2C, 0xD3, 0x25, 0x57, 0xA6, 0x40, 0x8E, 0x7F, 0x88, 0xC3, 0xB1, 0x33, 0x20, 0x93, 0x1F,
            0x87, 0x04, 0xE9, 0x0A, 0x0A, 0x7D, 0x32, 0xEE, 0x38, 0x24, 0x07, 0x99, 0xDE, 0x1C, 0x1A, 0x16,
            0x1E, 0x12, 0x0C, 0xE8, 0x44, 0xE2, 0x29, 0x00, 0x8E, 0xE4, 0x5A, 0x8D, 0xC3, 0x1D, 0x2C, 0x9C,
            0x99, 0x9D, 0x5A, 0xDD, 0xDE, 0xDB, 0xDF, 0xD9, 0xDD, 0x5A, 0x29, 0x2B, 0xAF, 0xAC, 0x98, 0xCE,
            0x0A, 0x78, 0x9D, 0x4A, 0x11, 0x28, 0x02, 0x48, 0x10, 0x4D, 0xFF, 0x16, 0x59, 0x16, 0x00, 0x51,
            0x65, 0x7B, 0x18, 0x3F, 0x8A, 0xA4, 0x94, 0x84, 0x8E, 0xEC, 0xB3, 0xF6, 0x51, 0x76, 0xEB, 0x33,
            0xBF, 0xB1, 0x3B, 0x29, 0xBB, 0xF6, 0xD9, 0xDD, 0xFD, 0xEE, 0xAC, 0xDD, 0xDD, 0x60, 0x80, 0xC1,
            0xDA, 0xC1, 0xE2, 0xDA, 0x77, 0xE0, 0x81, 0xAC, 0x84, 0xD2, 0x1D, 0xC3, 0xF4, 0x10, 0x73, 0xE9,
            0x96, 0xF3, 0x58, 0xCE, 0xDD, 0xE7, 0x7F, 0x3A, 0xCF, 0x39, 0xDF, 0xF9, 0xBE, 0xDF, 0xFF, 0x38,
            0xF6, 0xEA, 0xDD, 0x67, 0xC5, 0xCA, 0xD4, 0xB4, 0xF4, 0x8C, 0xCC, 0xAC, 0xEC, 0x9C, 0xDC, 0x3C,
            0x45, 0xBE, 0x52, 0xA5, 0xD6, 0x68, 0x75, 0x7A, 0x43, 0x41, 0x61, 0x51, 0xB1, 0x51, 0x28, 0x29,
            0x2D, 0x2B, 0xAF, 0xA8, 0xAC, 0xAA, 0xAE, 0xA9, 0xAD, 0xAB, 0x6F, 0xF8, 0xDE, 0x48, 0x57, 0xAD,
            0x5E, 0xD3, 0xB7, 0x9F, 0x93, 0x73, 0x5B, 0x33, 0x73, 0x0B, 0xA7, 0x40, 0x2B, 0x7B, 0x32, 0xFA,
            0xE2, 0xEA, 0x0C, 0x7A, 0x3F, 0x91, 0xAF, 0xAB, 0xB3, 0xB7, 0x22, 0x63, 0xE3, 0x79, 0xB3, 0xA5,
            0x8E, 0x23, 0xC9, 0xF4, 0x48, 0xDE, 0xFA, 0xD9, 0xDB, 0xBB, 0x54, 0x13, 0xCE, 0x0F, 0x3A, 0x7E,
            0xB2, 0x98, 0xF6, 0x0C, 0xE3, 0x63, 0x5C, 0x66, 0x46, 0x53, 0xF0, 0xBC, 0x75, 0xB8, 0xFB, 0x3E,
            0x12, 0xF0, 0x81, 0xF7, 0x1E, 0xEF, 0xB0, 0x95, 0x4E, 0x78, 0xC7, 0xCF, 0x35, 0x99, 0x5C, 0x4B,
            0x3D, 0xDE, 0xF0, 0x8B, 0x97, 0x38, 0x59, 0x93, 0x37, 0xA1, 0x7C, 0xC8, 0xA2, 0x8D, 0x76, 0xC4,
            0x35, 0x44, 0x7C, 0x7C, 0xC1, 0x47, 0x74, 0x28, 0xEF, 0x46, 0x48, 0x30, 0xAF, 0x2F, 0x1C, 0xE3,
            0x49, 0xEC, 0xAF, 0xF3, 0x81, 0xBD, 0xDF, 0x8C, 0x25, 0xC4, 0x13, 0xFE, 0x65, 0x69, 0x2E, 0x64,
            0xC9, 0x7D, 0xB4, 0x09, 0xEA, 0x66, 0x42, 0xEC, 0x49, 0xE7, 0xA6, 0xCB, 0xDF, 0xB5, 0xD8, 0x62,
            0x88, 0x40, 0x55, 0xAF, 0xE0, 0x5A, 0x72, 0xF4, 0x36, 0xED, 0x18, 0x85, 0xF8, 0x0B, 0xEB, 0x5C,
            0x64, 0xFD, 0x12, 0x30, 0x21, 0x67, 0xAB, 0xA9, 0xEC, 0x5B, 0x0A, 0xDE, 0x56, 0xEC, 0x4E, 0xE5,
            0x74, 0x19, 0x90, 0x74, 0x8F, 0x34, 0x70, 0x97, 0x72, 0x70, 0xEA, 0xB2, 0xB2, 0x02, 0x27, 0x14,
            0x20, 0x7F, 0x95, 0x54, 0x89, 0x6D, 0x6B, 0x3A, 0xB4, 0x96, 0x57, 0xAA, 0xF0, 0xBA, 0xFB, 0x75,
            0x0B, 0xF9, 0x3D, 0x0D, 0x06, 0xDD, 0xB9, 0x44, 0xB9, 0xD9, 0x3A, 0x2C, 0xF0, 0x9C, 0x61, 0x27,
            0x6F, 0xD0, 0xA3, 0xCB, 0xC1, 0x98, 0xF6, 0xD2, 0x67, 0x05, 0xD8, 0xB9, 0xAB, 0xBD, 0x1D, 0x59,
            0x51, 0x84, 0x91, 0xD1, 0xC7, 0x5A, 0x4B, 0xFF, 0x69, 0x04, 0x11, 0xEB, 0x78, 0x5E, 0x98, 0x0D,
            0xD9, 0xF0, 0x3B, 0x2A, 0xD6, 0x16, 0x06, 0xD3, 0x27, 0x11, 0x58, 0xFC, 0xC4, 0x29, 0x98, 0xCE,
            0x8A, 0x84, 0xF5, 0x25, 0xA7, 0x39, 0xC4, 0x2B, 0x0A, 0xAE, 0x7B, 0x3E, 0xB5, 0x26, 0x75, 0x31,
            0x58, 0x9E, 0xE7, 0x1C, 0x46, 0x7D, 0xE3, 0xD0, 0xE7, 0x50, 0x40, 0x35, 0xDD, 0xFC, 0x0D, 0x5E,
            0xCE, 0xFF, 0x76, 0x96, 0xD9, 0x27, 0xC0, 0x6C, 0xB2, 0x55, 0x0F, 0x59, 0xD7, 0x14, 0x1C, 0x9F,
            0x9B, 0x1C, 0x4B, 0x67, 0xA6, 0x20, 0x64, 0xC0, 0x83, 0xB6, 0xA4, 0x7D, 0x3A, 0xD6, 0x4A, 0xBB,
            0x52, 0xEA, 0x9A, 0x89, 0x3E, 0xBE, 0x27, 0x92, 0xA8, 0x67, 0x36, 0x3E, 0xF9, 0x9C, 0x76, 0x92,
            0x0D, 0xCC, 0xC6, 0xDB, 0x21, 0x97, 0xAD, 0x49, 0x4A, 0x2E, 0xE6, 0x16, 0x49, 0x75, 0xDC, 0xC1,
            0x3C, 0xF4, 0x7F, 0x18, 0x68, 0x23, 0x37, 0xCB, 0x87, 0xAF, 0xB5, 0x9F, 0xB9, 0x34, 0x5B, 0x89,
            0x8C, 0xFB, 0x7E, 0x4E, 0xF2, 0x5B, 0x2A, 0x78, 0xCC, 0xFB, 0xAD, 0x10, 0xF9, 0x2A, 0xF8, 0x47,
            0x44, 0x56, 0xD1, 0xB6, 0x6A, 0x98, 0xD8, 0x36, 0x98, 0x48, 0xFB, 0xA8, 0x31, 0x56, 0x2B, 0x73,
            0x94, 0x1F, 0xD4, 0x63, 0xEC, 0xB7, 0x9D, 0x2D, 0xA4, 0x9D, 0x0C, 0x58, 0xF5, 0x93, 0xAB, 0x01,
            0x33, 0x0D, 0x78, 0x51, 0x73, 0xD5, 0xC8, 0x2F, 0x36, 0x40, 0x32, 0xFA, 0x6B, 0x3D, 0x7D, 0x63,
            0xC0, 0xB2, 0x9E, 0x23, 0x4D, 0xE5, 0xBB, 0x04, 0x28, 0x4F, 0xF4, 0x29, 0xA0, 0xBF, 0x0A, 0xD0,
            0x7F, 0xEC, 0xDB, 0x8A, 0x1C, 0x15, 0x98, 0xAE, 0x67, 0x05, 0x10, 0xB1, 0xAA, 0x4D, 0x3A, 0x4A,
            0xA4, 0xBB, 0x54, 0x78, 0x3A, 0x5E, 0xDE, 0x4F, 0xF6, 0x6B, 0x1A, 0x3A, 0xB6, 0x7F, 0x1C, 0x47,
            0xBB, 0x27, 0xC3, 0xE1, 0xBA, 0xC9, 0x74, 0x62, 0xF7, 0x5F, 0x1C, 0xDF, 0x94, 0x93, 0xCB, 0x6D,
            0x8F, 0x87, 0x89, 0x9B, 0x69, 0x5B, 0xB9, 0xB7, 0x02, 0xAE, 0x53, 0x9F, 0xE8, 0x68, 0x9F, 0x14,
            0xF0, 0xF6, 0x5B, 0x72, 0x69, 0xD4, 0x63, 0x44, 0x1C, 0x3B, 0xD3, 0x4B, 0x36, 0x34, 0x0B, 0x0B,
            0xDA, 0x8C, 0xFF, 0x8E, 0x6B, 0x06, 0xEC, 0xD9, 0x68, 0xDD, 0x42, 0xDE, 0xD7, 0xC0, 0xE6, 0xED,
            0x9B, 0x8F, 0xA7, 0x92, 0x67, 0xB6, 0xB2, 0x37, 0x89, 0x90, 0x48, 0x4C, 0x4D, 0xC8, 0xB3, 0x50,
            0x2C, 0x7F, 0x69, 0x72, 0x93, 0xDA, 0x84, 0xC3, 0xD2, 0xB1, 0xB0, 0x16, 0xEB, 0x04, 0x4C, 0x2E,
            0xDC, 0x68, 0x29, 0xE7, 0x8D, 0x38, 0x7B, 0xAE, 0xA3, 0x03, 0x71, 0x0A, 0x42, 0x74, 0x74, 0x53,
            0x23, 0xD7, 0xBF, 0x81, 0xF3, 0x94, 0x2C, 0x4B, 0xE9, 0x7A, 0x25, 0x5B, 0x5F, 0xBC, 0x20, 0xEA,
            0xA0, 0x43, 0xB0, 0x23, 0x2F, 0x91, 0x35, 0x68, 0xB1, 0x33, 0x79, 0x84, 0x1F, 0xA9, 0xF9, 0x02,
            0xFF, 0x1B, 0x0D, 0xDF, 0xE9, 0xC9, 0x37, 0x98, 0x7B, 0x5A, 0xB6, 0x9C, 0x98, 0x44, 0xC3, 0x2B,
            0x7E, 0x62, 0x1E, 0xFD, 0x39, 0x0C, 0x43, 0x9E, 0x9D, 0x33, 0x91, 0xB7, 0x54, 0xC0, 0x6B, 0x1E,
            0x37, 0x85, 0x34, 0x46, 0x61, 0xA6, 0xF9, 0xAA, 0x36, 0xD2, 0x25, 0x02, 0xD6, 0x3A, 0xB4, 0xCB,
            0xA2, 0xF3, 0x3F, 0xC0, 0x39, 0xD0, 0xCA, 0x82, 0x84, 0x3C, 0x7B, 0x93, 0x42, 0xF7, 0x06, 0x89,
            0x3F, 0x92, 0xC3, 0x18, 0xDE, 0xB9, 0x8E, 0x1E, 0x88, 0x85, 0x64, 0x6E, 0x9A, 0x8D, 0x6C, 0x61,
            0x0A, 0xEA, 0x42, 0x2B, 0x93, 0xB8, 0xD4, 0x1C, 0x44, 0xF6, 0x58, 0xA3, 0xE5, 0xF4, 0x2A, 0x58,
            0x76, 0xAB, 0x68, 0x2D, 0x3F, 0x67, 0xC0, 0xF0, 0xFB, 0x07, 0x2B, 0xB9, 0xAF, 0x02, 0xEC, 0x82,
            0xBA, 0x99, 0x36, 0xBB, 0xD9, 0x9E, 0x58, 0x34, 0x5D, 0xFE, 0x2E, 0xB3, 0xB4, 0xEC, 0x04, 0xBA,
            0xE5, 0x0B, 0xCC, 0x8C, 0x1A, 0x15, 0xD7, 0x2E, 0x1E, 0xFE, 0x4F, 0x3F, 0xA8, 0xB9, 0xB2, 0x44,
            0x1C, 0x0F, 0xAD, 0x71, 0x22, 0xAA, 0x64, 0x71, 0xB8, 0x74, 0x6C, 0xEE, 0x65, 0xA7, 0xE2, 0x86,
            0xA7, 0x23, 0xF8, 0xEB, 0x5D, 0x25, 0xB5, 0xCD, 0x41, 0x6A, 0xE4, 0xFA, 0x01, 0xB2, 0xC1, 0x79,
            0x6C, 0xAD, 0xA9, 0x0A, 0xE6, 0xDD, 0x0D, 0xF9, 0x28, 0x54, 0x0E, 0x72, 0x91, 0xCF, 0x57, 0x62,
            0xF3, 0x38, 0x49, 0x25, 0x55, 0xA8, 0x70, 0x64, 0x77, 0x41, 0x11, 0x6F, 0x50, 0x01, 0x21, 0x5C,
            0x2D, 0xDF, 0xA8, 0x46, 0xDE, 0xBE, 0x01, 0x5A, 0xBE, 0x8D, 0x16, 0xD1, 0x8B, 0xD7, 0x12, 0x59,
            0x4F, 0x3D, 0x7B, 0x7D, 0x5E, 0x8F, 0x3E, 0xFE, 0xF7, 0x2D, 0x65, 0xBE, 0x06, 0xC4, 0x1D, 0xDA,
            0xD4, 0x56, 0x7A, 0xC0, 0x80, 0x05, 0x75, 0xC3, 0x0B, 0xF9, 0xFE, 0x05, 0xCC, 0x0B, 0xE6, 0x85,
            0x2C, 0x53, 0xDE, 0x82, 0x38, 0xCE, 0x0F, 0xAF, 0xD8, 0xF5, 0x56, 0xB5, 0x90, 0x9F, 0x12, 0x98,
            0xF6, 0xE7, 0x04, 0xE6, 0xF5, 0xA6, 0x47, 0xB6, 0xC7, 0x82, 0xE8, 0x51, 0x01, 0x8B, 0x07, 0x4D,
            0x71, 0x24, 0x4F, 0x05, 0xD1, 0x73, 0x3F, 0x3C, 0xD5, 0x9C, 0x91, 0x52, 0x01, 0x75, 0x41, 0x03,
            0x8B, 0xE9, 0xC6, 0x10, 0x1C, 0x5C, 0x6B, 0xD4, 0x73, 0xB5, 0x5A, 0x5C, 0xB8, 0x91, 0x50, 0x80,
            0x23, 0x02, 0x34, 0xCF, 0x07, 0x12, 0x79, 0xDB, 0x7C, 0x04, 0x37, 0x84, 0x9A, 0x91, 0xF4, 0x22,
            0x6C, 0xF3, 0x72, 0xAA, 0xC5, 0x2C, 0x35, 0xF3, 0x70, 0x27, 0x1D, 0x8C, 0x2B, 0x1A, 0x5E, 0xD2,
            0x92, 0x3F, 0xB1, 0x7C, 0xD8, 0x50, 0x4B, 0xB2, 0x5A, 0x0F, 0x07, 0xF7, 0xD4, 0x72, 0xEE, 0x9A,
            0xC0, 0x32, 0x54, 0x69, 0x60, 0x3A, 0x2C, 0x49, 0x40, 0xCF, 0xD3, 0x0F, 0x4D, 0xA5, 0xEE, 0x02,
            0x96, 0x5F, 0x5D, 0x34, 0x8B, 0xEC, 0x0D, 0x67, 0xEC, 0x78, 0x95, 0x83, 0x83, 0x51, 0x0E, 0x7D,
            0x65, 0x31, 0xC9, 0x70, 0xFD, 0x2D, 0xBE, 0x37, 0x19, 0xD3, 0x94, 0xC5, 0x35, 0x65, 0xD5, 0xB4,
            0x77, 0x28, 0xE2, 0xF7, 0xFE, 0x62, 0x41, 0x6C, 0x55, 0x2C, 0x83, 0x3E, 0x89, 0x88, 0x5A, 0xB5,
            0xCB, 0x56, 0xBE, 0xB4, 0x69, 0x9E, 0x2A, 0xF3, 0x1A, 0xAE, 0x29, 0x3B, 0xFA, 0x07, 0x9E, 0x65,
            0xDC, 0xCF, 0x6A, 0xA6, 0xCF, 0x84, 0x3C, 0x6C, 0x6E, 0x67, 0x96, 0x40, 0xAF, 0x26, 0x62, 0xF3,
            0xD6, 0x6E, 0xED, 0xC9, 0x23, 0x39, 0x8E, 0x1F, 0xD5, 0x96, 0xD0, 0xF6, 0xC9, 0xB8, 0x16, 0x97,
            0xD8, 0x4A, 0x7A, 0x32, 0x1F, 0xCD, 0xFB, 0x5C, 0x96, 0x09, 0x86, 0xC7, 0x4F, 0x20, 0x62, 0x75,
            0xEC, 0x32, 0xC2, 0x95, 0x78, 0xDE, 0x81, 0xF1, 0x9A, 0x5F, 0x0B, 0x52, 0x13, 0x0A, 0x6B, 0xAB,
            0xDC, 0x42, 0xBA, 0x33, 0x0C, 0x92, 0x5B, 0x65, 0x63, 0x48, 0x4C, 0x94, 0xC8, 0x8A, 0xAF, 0x18,
            0x56, 0x70, 0xAB, 0x3B, 0xD9, 0x97, 0xC8, 0x3E, 0xAF, 0x4E, 0x41, 0x33, 0x7E, 0x9F, 0x66, 0xB0,
            0x7D, 0xBB, 0x92, 0x83, 0x21, 0x57, 0x8F, 0x96, 0x22, 0x57, 0x81, 0x23, 0xE7, 0xCA, 0x1B, 0x61,
            0x2B, 0x32, 0x61, 0xA9, 0x06, 0x19, 0x3B, 0xC7, 0x95, 0xF0, 0x29, 0x3A, 0x36, 0xDF, 0x65, 0x05,
            0xB0, 0xEE, 0xA2, 0xFB, 0xCE, 0xFD, 0xA3, 0xF8, 0xFF, 0xE3, 0x2F, 0xB7, 0xF1, 0xD4, 0xD0, 0xDB,
            0x0F, 0x30, 0xAD, 0x76, 0xAD, 0x0D, 0x79, 0x21, 0x47, 0xC5, 0xAC, 0xF1, 0x0B, 0x88, 0x4B, 0x1C,
            0xCC, 0x4C, 0x85, 0x4A, 0xFA, 0x3E, 0x05, 0xD9, 0x21, 0x5E, 0x12, 0x32, 0x23, 0x57, 0xD4, 0x43,
            0x8D, 0xF0, 0x81, 0x3B, 0x2B, 0xF8, 0x00, 0x03, 0x88, 0x58, 0xA9, 0xAE, 0xBD, 0x5E, 0xD3, 0x3F,
            0x02, 0xF0, 0xD6, 0x2E, 0xD6, 0x91, 0x44, 0xBF, 0x41, 0xA0, 0x57, 0xE1, 0x1C, 0xF2, 0x2C, 0x0A,
            0xD9, 0x7E, 0xBD, 0xE3, 0xE9, 0xF0, 0x24, 0x36, 0x5E, 0x40, 0x36, 0xA2, 0x66, 0x6D, 0x6C, 0xC0,
            0x47, 0x15, 0xC3, 0xFB, 0x1D, 0x03, 0x1C, 0x02, 0xAD, 0xA4, 0xA4, 0x6A, 0x70, 0x9E, 0x19, 0x21,
            0xC3, 0x11, 0x7D, 0x23, 0xD8, 0x9D, 0xC8, 0x7C, 0xD0, 0x47, 0x7F, 0x37, 0x87, 0xD2, 0x5F, 0xB0,
            0x73, 0xEC, 0x66, 0x33, 0x22, 0xDD, 0x80, 0x09, 0x01, 0x81, 0x75, 0xB4, 0xD3, 0x36, 0x78, 0x5D,
            0xB1, 0x2A, 0xA3, 0x9D, 0x76, 0xE3, 0x72, 0x68, 0x75, 0x09, 0xE5, 0xFF, 0x03, 0x5E, 0xE1, 0xD0,
            0x82, 0x2C, 0x39, 0x80, 0xB5, 0xCD, 0x2E, 0x3E, 0x0C, 0xD6, 0x43, 0x8E, 0x63, 0xE2, 0xF0, 0x01,
            0x47, 0xE9, 0xB7, 0x53, 0x48, 0x4D, 0x56, 0x0B, 0x74, 0xF1, 0x39, 0xD1, 0x54, 0x17, 0xF0, 0xF4,
            0xE1, 0x97, 0x3C, 0xCA, 0x5F, 0x42, 0xF0, 0x54, 0x1A, 0x4B, 0x7B, 0x5F, 0x15, 0x81, 0x74, 0x1D,
            0x67, 0x8F, 0x9D, 0x7A, 0x4F, 0xAF, 0x06, 0x88, 0xA2, 0xDF, 0x86, 0xF5, 0xBB, 0x4B, 0x6E, 0xA4,
            0x73, 0x20, 0x24, 0x11, 0x5B, 0xDA, 0x90, 0x6B, 0x41, 0x70, 0xDD, 0xB1, 0x5D, 0x41, 0x87, 0xDD,
            0x83, 0xAB, 0x7B, 0x0F, 0x17, 0xA2, 0xBE, 0x0F, 0xAF, 0x07, 0x9C, 0x96, 0x5E, 0x0D, 0xC6, 0x27,
            0xB9, 0xA7, 0x84, 0x6C, 0x7A, 0x08, 0xAF, 0xC6, 0x79, 0x26, 0x64, 0xDD, 0x63, 0xF0, 0xAB, 0xA6,
            0xD5, 0x53, 0xFF, 0xA7, 0xF0, 0x1F, 0xDD, 0x25, 0x9F, 0xFE, 0xF1, 0x1C, 0x83, 0x06, 0xD6, 0xD6,
            0xD3, 0x76, 0x2F, 0xC5, 0xCF, 0x5F, 0x61, 0xF8, 0x50, 0x7D, 0x29, 0x4D, 0x0A, 0x81, 0xF5, 0xB2,
            0xB7, 0x16, 0x64, 0x6A, 0x28, 0xB2, 0x0F, 0x8F, 0xAA, 0xA0, 0xA6, 0x7F, 0xE0, 0xF2, 0x88, 0x7E,
            0x85, 0xB4, 0xFE, 0x0D, 0x06, 0x25, 0x8C, 0x5E, 0x48, 0x2D, 0xDF, 0x83, 0xF5, 0xCC, 0x8F, 0x60,
            0xBD, 0x97, 0xC7, 0x34, 0x9F, 0x73, 0x3E, 0x64, 0x74, 0x18, 0xA2, 0x77, 0x6C, 0x73, 0x20, 0x89,
            0xE1, 0x98, 0x30, 0x33, 0x70, 0x31, 0x39, 0x12, 0x01, 0xE5, 0x82, 0x8E, 0x9F, 0xE9, 0xAE, 0xCF,
            0x08, 0x74, 0xCB, 0x18, 0x40, 0x96, 0xFF, 0x29, 0xB2, 0x28, 0x9A, 0x89, 0xFE, 0x21, 0x16, 0xA4,
            0x97, 0x83, 0x2B, 0x99, 0xF4, 0x0D, 0xFE, 0x96, 0xF9, 0x3D, 0x64, 0xAD, 0x12, 0x30, 0x4D, 0xB9,
            0xAC, 0x9E, 0x3B, 0x99, 0x28, 0x9A, 0x36, 0x99, 0x85, 0xD9, 0x29, 0x15, 0x15, 0x2F, 0xCC, 0x72,
            0x39, 0x97, 0x74, 0x74, 0x3C, 0x95, 0xEE, 0x21, 0x5B, 0x96, 0x89, 0xB3, 0xA7, 0x52, 0xB4, 0x34,
            0x25, 0x9B, 0x8D, 0x37, 0x3B, 0x0F, 0x19, 0x67, 0xA6, 0xB7, 0x94, 0xD6, 0x29, 0x44, 0x40, 0x2B,
            0x11, 0xD2, 0xE1, 0x66, 0x2B, 0xD9, 0xEF, 0x2A, 0x66, 0x0A, 0x3B, 0x0D, 0x10, 0xB0, 0x43, 0x87,
            0x79, 0x5A, 0x28, 0xDF, 0x8C, 0xB6, 0x25, 0x31, 0x3A, 0xDC, 0x32, 0x44, 0x5B, 0xCB, 0xBB, 0x1B,
            0xD0, 0x6D, 0xD5, 0x3D, 0x81, 0x3B, 0x5F, 0xC0, 0x42, 0xA7, 0x2D, 0x14, 0x61, 0x52, 0x0C, 0xD2,
            0xCE, 0xD2, 0x41, 0x76, 0xCF, 0xC8, 0xCC, 0xF0, 0x5D, 0x80, 0xFD, 0x5F, 0x4C, 0xB4, 0x6F, 0xBE,
            0x58, 0x34, 0xDD, 0xFE, 0xAE, 0xE6, 0x69, 0xF8, 0x24, 0x20, 0x7E, 0xDA, 0x2C, 0x35, 0x1D, 0x9B,
            0x0A, 0x65, 0xE0, 0x90, 0x06, 0x4E, 0x9B, 0x8A, 0xE5, 0xAE, 0x7D, 0xAB, 0xB9, 0xB1, 0x0A, 0x74,
            0x9C, 0xF0, 0xB1, 0x94, 0x56, 0x28, 0x70, 0xF6, 0x9D, 0xCE, 0x8A, 0xDC, 0x56, 0x8A, 0x32, 0xAB,
            0xF1, 0x7A, 0x74, 0x90, 0x8B, 0x74, 0x92, 0x8E, 0x65, 0x60, 0xBA, 0x1E, 0x79, 0x17, 0x47, 0xD4,
            0x60, 0x90, 0xD8, 0xF7, 0xEC, 0x05, 0x96, 0x65, 0x67, 0x01, 0xF7, 0x8C, 0x6F, 0x5B, 0xCA, 0x3D,
            0x04, 0x68, 0x3E, 0x8F, 0x74, 0x90, 0x0E, 0x13, 0x30, 0xF9, 0xE3, 0x42, 0x0D, 0xBF, 0xE3, 0x07,
            0x93, 0xA6, 0x6F, 0x1C, 0x18, 0x48, 0x93, 0xE3, 0xD8, 0xF2, 0x32, 0x95, 0x60, 0x8C, 0xD2, 0x82,
            0x1F, 0x79, 0xA8, 0x25, 0x69, 0x13, 0x0D, 0x89, 0xF6, 0x61, 0x08, 0x7D, 0x10, 0x21, 0xCA, 0xA2,
            0x11, 0x1F, 0x8D, 0xAC, 0x4F, 0x8F, 0x11, 0x40, 0x0C, 0x55, 0xC5, 0xDC, 0x7C, 0x85, 0x28, 0x7B,
            0x2A, 0x3E, 0x4C, 0x38, 0x6F, 0x2F, 0x1D, 0x27, 0xB2, 0x34, 0x2A, 0x91, 0x31, 0x6E, 0x88, 0xC0,
            0x18, 0x5C, 0xAC, 0xC0, 0xF2, 0xAA, 0x8E, 0x49, 0x5C, 0x7D, 0xD6, 0x0F, 0x26, 0x7C, 0x59, 0x6A,
            0x4E, 0xBC, 0x1F, 0xE0, 0xEC, 0x9D, 0xD1, 0x3C, 0xB1, 0x7E, 0x2F, 0xF6, 0xA1, 0x08, 0x0C, 0xEA,
            0xB9, 0xF2, 0x3E, 0xF5, 0x8F, 0x46, 0xA0, 0xE2, 0x63, 0x23, 0xB7, 0x33, 0x9E, 0xF5, 0xD3, 0x77,
            0x49, 0x4C, 0x56, 0xD7, 0x34, 0x58, 0x97, 0x27, 0x67, 0x70, 0x49, 0x99, 0x08, 0x11, 0x4E, 0x28,
            0xB8, 0xC7, 0xB9, 0x18, 0x12, 0x79, 0xDD, 0x59, 0xBA, 0x32, 0x1F, 0x49, 0x5B, 0x7C, 0xEB, 0xF8,
            0xEB, 0x2A, 0x38, 0x77, 0xF8, 0xA2, 0x81, 0x5A, 0x23, 0xEA, 0xA4, 0xC7, 0x4F, 0x43, 0xC2, 0x8A,
            0xF9, 0x88, 0x02, 0xC6, 0xDA, 0xF1, 0x3F, 0x98, 0xE0, 0xC0, 0x1F, 0xFC, 0x89, 0x64, 0xDF, 0x43,
            0xC7, 0x84, 0xF2, 0x85, 0x24, 0xFE, 0x23, 0xE6, 0x06, 0xBB, 0xBD, 0xA4, 0x97, 0x9B, 0xEC, 0xB5,
            0xE1, 0x5F, 0x4A, 0x6E, 0x69, 0x32, 0xEB, 0xFF, 0x2D, 0x72, 0xD8, 0xF9, 0xA5, 0xE9, 0x7F, 0xF7,
            0xEF, 0xB7, 0x30, 0x25, 0xCB, 0x7E, 0x30, 0x81, 0x31, 0xF4, 0x00, 0xA6, 0x4D, 0x0A, 0x4D, 0xA2,
            0xE6, 0xB7, 0x10, 0xFF, 0xAD, 0xB2, 0x96, 0xDE, 0x7D, 0x22, 0xC6, 0xEA, 0x35, 0xA6, 0xDF, 0x9C,
            0x10, 0x49, 0x3B, 0xC8, 0x31, 0xD0, 0x31, 0x7C, 0x2E, 0xB1, 0xFC, 0x2C, 0xEA, 0x1A, 0x87, 0xCB,
            0xE7, 0x23, 0xB2, 0xE9, 0xF9, 0x44, 0xC6, 0x72, 0x43, 0xAA, 0x68, 0xE7, 0x2C, 0x76, 0x2E, 0xD8,
            0xA5, 0x10, 0xE7, 0xA9, 0xC2, 0xC1, 0xEB, 0xC4, 0x46, 0x36, 0x5A, 0x8B, 0xE1, 0x1F, 0x4E, 0x99,
            0x93, 0xAD, 0x06, 0x66, 0xD3, 0x77, 0x45, 0x70, 0xFC, 0xEB, 0xDC, 0xDA, 0xDC, 0x28, 0xE6, 0xA4,
            0x32, 0xA0, 0xF5, 0xC9, 0xC7, 0x84, 0x8A, 0x7D, 0xED, 0xC8, 0xEF, 0x1A, 0x84, 0x98, 0x5D, 0x2A,
            0xA3, 0x33, 0x0C, 0x0C, 0x6C, 0xF5, 0x45, 0x68, 0x3E, 0xC7, 0x2E, 0x2F, 0x61, 0x93, 0x96, 0x95,
            0xB1, 0xD7, 0xF7, 0x2B, 0x30, 0xBC, 0x9F, 0xAF, 0x3F, 0xF5, 0xAB, 0xC6, 0xAB, 0x65, 0x6F, 0x86,
            0x92, 0xA0, 0x3A, 0x98, 0x7D, 0x1C, 0x7C, 0x84, 0x28, 0x1A, 0x61, 0xBC, 0x64, 0x9B, 0x4A, 0x87,
            0xB4, 0x94, 0x36, 0x6F, 0x62, 0xB0, 0x99, 0xD4, 0x61, 0x6D, 0x69, 0x57, 0x32, 0xDE, 0x46, 0x3A,
            0x4A, 0x38, 0xDD, 0x85, 0x58, 0x38, 0xB3, 0xF7, 0xF9, 0xCE, 0xD2, 0xFF, 0x01
        };
    }
}

// ===== Codecs/Atrac9/Quantization.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using System;
    internal static class Quantization
    {
        public static void DequantizeSpectra(Block block)
        {
            foreach (Channel channel in block.Channels)
            {
                Array.Clear(channel.Spectra, 0, channel.Spectra.Length);

                for (int i = 0; i < channel.CodedQuantUnits; i++)
                {
                    DequantizeQuantUnit(channel, i);
                }
            }
        }

        private static void DequantizeQuantUnit(Channel channel, int band)
        {
            int subBandIndex = Tables.QuantUnitToCoeffIndex[band];
            int subBandCount = Tables.QuantUnitToCoeffCount[band];
            double stepSize = Tables.QuantizerStepSize[channel.Precisions[band]];
            double stepSizeFine = Tables.QuantizerFineStepSize[channel.PrecisionsFine[band]];

            for (int sb = 0; sb < subBandCount; sb++)
            {
                double coarse = channel.QuantizedSpectra[subBandIndex + sb] * stepSize;
                double fine = channel.QuantizedSpectraFine[subBandIndex + sb] * stepSizeFine;
                channel.Spectra[subBandIndex + sb] = coarse + fine;
            }
        }

        public static void ScaleSpectrum(Block block)
        {
            foreach (Channel channel in block.Channels)
            {
                ScaleSpectrum(channel);
            }
        }

        private static void ScaleSpectrum(Channel channel)
        {
            int quantUnitCount = channel.Block.QuantizationUnitCount;
            double[] spectra = channel.Spectra;

            for (int i = 0; i < quantUnitCount; i++)
            {
                for (int sb = Tables.QuantUnitToCoeffIndex[i]; sb < Tables.QuantUnitToCoeffIndex[i + 1]; sb++)
                {
                    spectra[sb] *= Tables.SpectrumScale[channel.ScaleFactors[i]];
                }
            }
        }
    }
}

// ===== Codecs/Atrac9/ScaleFactors.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using System;
    using System.IO;
    using VGAudio.Utilities;
    using static VGAudio.Codecs.Atrac9.Tables;
    internal static class ScaleFactors
    {
        public static void Read(BitReader reader, Channel channel)
        {
            Array.Clear(channel.ScaleFactors, 0, channel.ScaleFactors.Length);

            channel.ScaleFactorCodingMode = reader.ReadInt(2);
            if (channel.ChannelIndex == 0)
            {
                switch (channel.ScaleFactorCodingMode)
                {
                    case 0:
                        ReadVlcDeltaOffset(reader, channel);
                        break;
                    case 1:
                        ReadClcOffset(reader, channel);
                        break;
                    case 2:
                        if (channel.Block.FirstInSuperframe) throw new InvalidDataException();
                        ReadVlcDistanceToBaseline(reader, channel, channel.ScaleFactorsPrev, channel.Block.QuantizationUnitsPrev);
                        break;
                    case 3:
                        if (channel.Block.FirstInSuperframe) throw new InvalidDataException();
                        ReadVlcDeltaOffsetWithBaseline(reader, channel, channel.ScaleFactorsPrev, channel.Block.QuantizationUnitsPrev);
                        break;
                }
            }
            else
            {
                switch (channel.ScaleFactorCodingMode)
                {
                    case 0:
                        ReadVlcDeltaOffset(reader, channel);
                        break;
                    case 1:
                        ReadVlcDistanceToBaseline(reader, channel, channel.Block.Channels[0].ScaleFactors, channel.Block.ExtensionUnit);
                        break;
                    case 2:
                        ReadVlcDeltaOffsetWithBaseline(reader, channel, channel.Block.Channels[0].ScaleFactors, channel.Block.ExtensionUnit);
                        break;
                    case 3:
                        if (channel.Block.FirstInSuperframe) throw new InvalidDataException();
                        ReadVlcDistanceToBaseline(reader, channel, channel.ScaleFactorsPrev, channel.Block.QuantizationUnitsPrev);
                        break;
                }
            }

            for (int i = 0; i < channel.Block.ExtensionUnit; i++)
            {
                if (channel.ScaleFactors[i] < 0 || channel.ScaleFactors[i] > 31)
                {
                    throw new InvalidDataException("Scale factor values are out of range.");
                }
            }

            Array.Copy(channel.ScaleFactors, channel.ScaleFactorsPrev, channel.ScaleFactors.Length);
        }

        private static void ReadClcOffset(BitReader reader, Channel channel)
        {
            const int maxBits = 5;
            int[] sf = channel.ScaleFactors;
            int bitLength = reader.ReadInt(2) + 2;
            int baseValue = bitLength < maxBits ? reader.ReadInt(maxBits) : 0;

            for (int i = 0; i < channel.Block.ExtensionUnit; i++)
            {
                sf[i] = reader.ReadInt(bitLength) + baseValue;
            }
        }

        private static void ReadVlcDeltaOffset(BitReader reader, Channel channel)
        {
            int weightIndex = reader.ReadInt(3);
            byte[] weights = ScaleFactorWeights[weightIndex];

            int[] sf = channel.ScaleFactors;
            int baseValue = reader.ReadInt(5);
            int bitLength = reader.ReadInt(2) + 3;
            HuffmanCodebook codebook = HuffmanScaleFactorsUnsigned[bitLength];

            sf[0] = reader.ReadInt(bitLength);

            for (int i = 1; i < channel.Block.ExtensionUnit; i++)
            {
                int delta = Unpack.ReadHuffmanValue(codebook, reader);
                sf[i] = (sf[i - 1] + delta) & (codebook.ValueMax - 1);
            }

            for (int i = 0; i < channel.Block.ExtensionUnit; i++)
            {
                sf[i] += baseValue - weights[i];
            }
        }

        private static void ReadVlcDistanceToBaseline(BitReader reader, Channel channel, int[] baseline, int baselineLength)
        {
            int[] sf = channel.ScaleFactors;
            int bitLength = reader.ReadInt(2) + 2;
            HuffmanCodebook codebook = HuffmanScaleFactorsSigned[bitLength];
            int unitCount = Math.Min(channel.Block.ExtensionUnit, baselineLength);

            for (int i = 0; i < unitCount; i++)
            {
                int distance = Unpack.ReadHuffmanValue(codebook, reader, true);
                sf[i] = (baseline[i] + distance) & 31;
            }

            for (int i = unitCount; i < channel.Block.ExtensionUnit; i++)
            {
                sf[i] = reader.ReadInt(5);
            }
        }

        private static void ReadVlcDeltaOffsetWithBaseline(BitReader reader, Channel channel, int[] baseline, int baselineLength)
        {
            int[] sf = channel.ScaleFactors;
            int baseValue = reader.ReadOffsetBinary(5, BitReader.OffsetBias.Negative);
            int bitLength = reader.ReadInt(2) + 1;
            HuffmanCodebook codebook = HuffmanScaleFactorsUnsigned[bitLength];
            int unitCount = Math.Min(channel.Block.ExtensionUnit, baselineLength);

            sf[0] = reader.ReadInt(bitLength);

            for (int i = 1; i < unitCount; i++)
            {
                int delta = Unpack.ReadHuffmanValue(codebook, reader);
                sf[i] = (sf[i - 1] + delta) & (codebook.ValueMax - 1);
            }

            for (int i = 0; i < unitCount; i++)
            {
                sf[i] += baseValue + baseline[i];
            }

            for (int i = unitCount; i < channel.Block.ExtensionUnit; i++)
            {
                sf[i] = reader.ReadInt(5);
            }
        }
    }
}

// ===== Codecs/Atrac9/Stereo.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using static VGAudio.Codecs.Atrac9.Tables;
    internal static class Stereo
    {
        public static void ApplyIntensityStereo(Block block)
        {
            if (block.BlockType != BlockType.Stereo) return;

            int totalUnits = block.QuantizationUnitCount;
            int stereoUnits = block.StereoQuantizationUnit;
            if (stereoUnits >= totalUnits) return;

            Channel source = block.PrimaryChannel;
            Channel dest = block.SecondaryChannel;

            for (int i = stereoUnits; i < totalUnits; i++)
            {
                int sign = block.JointStereoSigns[i];
                for (int sb = QuantUnitToCoeffIndex[i]; sb < QuantUnitToCoeffIndex[i + 1]; sb++)
                {
                    if (sign > 0)
                    {
                        dest.Spectra[sb] = -source.Spectra[sb];
                    }
                    else
                    {
                        dest.Spectra[sb] = source.Spectra[sb];
                    }
                }
            }
        }
    }
}

// ===== Codecs/Atrac9/Tables.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using System;
    using VGAudio.Utilities;
    using static VGAudio.Codecs.Atrac9.BitAllocation;
    using static VGAudio.Codecs.Atrac9.PackedTables;
    internal static class Tables
    {
        static Tables()
        {
            Array[] arrays = ArrayUnpacker.UnpackArrays(PackedTables.Tables);

            HuffmanSpectrumA = GenerateHuffmanCodebooks((short[][][])arrays[4], (byte[][][])arrays[0], (byte[][])arrays[6]);
            HuffmanSpectrumB = GenerateHuffmanCodebooks((short[][][])arrays[5], (byte[][][])arrays[1], (byte[][])arrays[7]);
            HuffmanSpectrum = new[] { HuffmanSpectrumA, HuffmanSpectrumB };

            HuffmanScaleFactorsUnsigned = GenerateHuffmanCodebooks((short[][])arrays[9], (byte[][])arrays[2], (byte[])arrays[8]);
            HuffmanScaleFactorsSigned = GenerateHuffmanCodebooks((short[][])arrays[10], (byte[][])arrays[3], (byte[])arrays[8]);

            ScaleFactorWeights = (byte[][])arrays[11];

            BexGroupInfo = (byte[][])arrays[12];
            BexEncodedValueCounts = (byte[][])arrays[13];
            BexDataLengths = (byte[][][])arrays[14];

            BexMode0Bands3 = (double[][])arrays[15];
            BexMode0Bands4 = (double[][])arrays[16];
            BexMode0Bands5 = (double[][])arrays[17];
            BexMode2Scale = (double[])arrays[18];
            BexMode3Initial = (double[])arrays[19];
            BexMode3Rate = (double[])arrays[20];
            BexMode4Multiplier = (double[])arrays[21];
        }

        public static int MaxHuffPrecision(bool highSampleRate) => highSampleRate ? 1 : 7;
        public static int MinBandCount(bool highSampleRate) => highSampleRate ? 1 : 3;
        public static int MaxExtensionBand(bool highSampleRate) => highSampleRate ? 16 : 18;

        public static readonly int[] SampleRates =
        {
            11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000,
            44100, 48000, 64000, 88200, 96000, 128000, 176400, 192000
        };

        public static readonly byte[] SamplingRateIndexToFrameSamplesPower = { 6, 6, 7, 7, 7, 8, 8, 8, 6, 6, 7, 7, 7, 8, 8, 8 };

        // From sampling rate index
        public static readonly byte[] MaxBandCount = { 8, 8, 12, 12, 12, 18, 18, 18, 8, 8, 12, 12, 12, 16, 16, 16 };
        public static readonly byte[] BandToQuantUnitCount = { 0, 4, 8, 10, 12, 13, 14, 15, 16, 18, 20, 21, 22, 23, 24, 25, 26, 28, 30 };

        public static readonly byte[] QuantUnitToCoeffCount =
        {
            02, 02, 02, 02, 02, 02, 02, 02, 04, 04, 04, 04, 08, 08, 08,
            08, 08, 08, 08, 08, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16
        };

        public static readonly short[] QuantUnitToCoeffIndex =
        {
            0, 2, 4, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 40, 48, 56,
            64, 72, 80, 88, 96, 112, 128, 144, 160, 176, 192, 208, 224, 240, 256
        };

        public static readonly byte[] QuantUnitToCodebookIndex =
        {
            0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2,
            2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3
        };

        public static readonly ChannelConfig[] ChannelConfig =
        {
            new ChannelConfig(BlockType.Mono),
            new ChannelConfig(BlockType.Mono, BlockType.Mono),
            new ChannelConfig(BlockType.Stereo),
            new ChannelConfig(BlockType.Stereo, BlockType.Mono, BlockType.LFE, BlockType.Stereo),
            new ChannelConfig(BlockType.Stereo, BlockType.Mono, BlockType.LFE, BlockType.Stereo, BlockType.Stereo),
            new ChannelConfig(BlockType.Stereo, BlockType.Stereo)
        };

        public static readonly HuffmanCodebook[] HuffmanScaleFactorsUnsigned;
        public static readonly HuffmanCodebook[] HuffmanScaleFactorsSigned;
        public static readonly HuffmanCodebook[][] HuffmanSpectrumA;
        public static readonly HuffmanCodebook[][] HuffmanSpectrumB;
        public static readonly HuffmanCodebook[][][] HuffmanSpectrum;

        public static readonly double[][] MdctWindow = { GenerateMdctWindow(6), GenerateMdctWindow(7), GenerateMdctWindow(8) };
        public static readonly double[][] ImdctWindow = { GenerateImdctWindow(6), GenerateImdctWindow(7), GenerateImdctWindow(8) };

        public static readonly double[] SpectrumScale = Arrays.Generate(32, SpectrumScaleFunction);
        public static readonly double[] QuantizerStepSize = Arrays.Generate(16, QuantizerStepSizeFunction);
        public static readonly double[] QuantizerInverseStepSize = Arrays.Generate(16, QuantizerInverseStepSizeFunction);
        public static readonly double[] QuantizerFineStepSize = Arrays.Generate(16, QuantizerFineStepSizeFunction);

        public static readonly byte[][] GradientCurves = GenerateGradientCurves();
        public static readonly byte[][] ScaleFactorWeights;

        public static readonly double[][] BexMode0Bands3;
        public static readonly double[][] BexMode0Bands4;
        public static readonly double[][] BexMode0Bands5;
        public static readonly double[] BexMode2Scale;
        public static readonly double[] BexMode3Initial;
        public static readonly double[] BexMode3Rate;
        public static readonly double[] BexMode4Multiplier;

        public static readonly byte[][] BexGroupInfo;
        public static readonly byte[][] BexEncodedValueCounts;
        public static readonly byte[][][] BexDataLengths;

        private static double QuantizerStepSizeFunction(int x) => 2.0 / ((1 << (x + 1)) - 1);
        private static double QuantizerInverseStepSizeFunction(int x) => 1 / QuantizerStepSizeFunction(x);
        private static double QuantizerFineStepSizeFunction(int x) => QuantizerStepSizeFunction(x) / ushort.MaxValue;
        private static double SpectrumScaleFunction(int x) => Math.Pow(2, x - 15);

        private static double[] GenerateImdctWindow(int frameSizePower)
        {
            int frameSize = 1 << frameSizePower;
            var output = new double[frameSize];

            double[] a1 = GenerateMdctWindow(frameSizePower);

            for (int i = 0; i < frameSize; i++)
            {
                output[i] = a1[i] / (a1[frameSize - 1 - i] * a1[frameSize - 1 - i] + a1[i] * a1[i]);
            }
            return output;
        }

        private static double[] GenerateMdctWindow(int frameSizePower)
        {
            int frameSize = 1 << frameSizePower;
            var output = new double[frameSize];

            for (int i = 0; i < frameSize; i++)
            {
                output[i] = (Math.Sin(((i + 0.5) / frameSize - 0.5) * Math.PI) + 1.0) * 0.5;
            }

            return output;
        }
    }
}

// ===== Codecs/Atrac9/Unpack.cs =====
namespace VGAudio.Codecs.Atrac9
{
    using System;
    using System.IO;
    using VGAudio.Utilities;
    using static VGAudio.Codecs.Atrac9.BitAllocation;
    using static VGAudio.Codecs.Atrac9.Tables;
    internal static class Unpack
    {
        public static void UnpackFrame(BitReader reader, Frame frame)
        {
            foreach (Block block in frame.Blocks)
            {
                UnpackBlock(reader, block);
            }
        }

        private static void UnpackBlock(BitReader reader, Block block)
        {
            ReadBlockHeader(reader, block);

            if (block.BlockType == BlockType.LFE)
            {
                UnpackLfeBlock(reader, block);
            }
            else
            {
                UnpackStandardBlock(reader, block);
            }

            reader.AlignPosition(8);
        }

        private static void ReadBlockHeader(BitReader reader, Block block)
        {
            bool firstInSuperframe = block.Frame.FrameIndex == 0;
            block.FirstInSuperframe = !reader.ReadBool();
            block.ReuseBandParams = reader.ReadBool();

            if (block.FirstInSuperframe != firstInSuperframe)
            {
                throw new InvalidDataException();
            }

            if (firstInSuperframe && block.ReuseBandParams && block.BlockType != BlockType.LFE)
            {
                throw new InvalidDataException();
            }
        }

        private static void UnpackStandardBlock(BitReader reader, Block block)
        {
            Channel[] channels = block.Channels;

            if (!block.ReuseBandParams)
            {
                ReadBandParams(reader, block);
            }

            ReadGradientParams(reader, block);
            CreateGradient(block);
            ReadStereoParams(reader, block);
            ReadExtensionParams(reader, block);

            foreach (Channel channel in channels)
            {
                channel.UpdateCodedUnits();

                ScaleFactors.Read(reader, channel);
                CalculateMask(channel);
                CalculatePrecisions(channel);
                CalculateSpectrumCodebookIndex(channel);

                ReadSpectra(reader, channel);
                ReadSpectraFine(reader, channel);
            }

            block.QuantizationUnitsPrev = block.BandExtensionEnabled ? block.ExtensionUnit : block.QuantizationUnitCount;
        }

        private static void ReadBandParams(BitReader reader, Block block)
        {
            int minBandCount = MinBandCount(block.Config.HighSampleRate);
            int maxExtensionBand = MaxExtensionBand(block.Config.HighSampleRate);
            block.BandCount = reader.ReadInt(4);
            block.BandCount += minBandCount;
            block.QuantizationUnitCount = BandToQuantUnitCount[block.BandCount];
            if (block.BandCount > MaxBandCount[block.Config.SampleRateIndex])
            {
                throw new InvalidDataException();
            }

            if (block.BlockType == BlockType.Stereo)
            {
                block.StereoBand = reader.ReadInt(4);
                block.StereoBand += minBandCount;
                block.StereoQuantizationUnit = BandToQuantUnitCount[block.StereoBand];
            }
            else
            {
                block.StereoBand = block.BandCount;
            }

            if (block.StereoBand > block.BandCount)
            {
                throw new InvalidDataException();
            }

            block.BandExtensionEnabled = reader.ReadBool();
            if (block.BandExtensionEnabled)
            {
                block.ExtensionBand = reader.ReadInt(4);
                block.ExtensionBand += minBandCount;

                if (block.ExtensionBand < block.BandCount || block.ExtensionBand > maxExtensionBand)
                {
                    throw new InvalidDataException();
                }

                block.ExtensionUnit = BandToQuantUnitCount[block.ExtensionBand];
            }
            else
            {
                block.ExtensionBand = block.BandCount;
                block.ExtensionUnit = block.QuantizationUnitCount;
            }
        }

        private static void ReadGradientParams(BitReader reader, Block block)
        {
            block.GradientMode = reader.ReadInt(2);
            if (block.GradientMode > 0)
            {
                block.GradientEndUnit = 31;
                block.GradientEndValue = 31;
                block.GradientStartUnit = reader.ReadInt(5);
                block.GradientStartValue = reader.ReadInt(5);
            }
            else
            {
                block.GradientStartUnit = reader.ReadInt(6);
                block.GradientEndUnit = reader.ReadInt(6) + 1;
                block.GradientStartValue = reader.ReadInt(5);
                block.GradientEndValue = reader.ReadInt(5);
            }
            block.GradientBoundary = reader.ReadInt(4);

            if (block.GradientBoundary > block.QuantizationUnitCount)
            {
                throw new InvalidDataException();
            }
            if (block.GradientStartUnit < 1 || block.GradientStartUnit >= 48)
            {
                throw new InvalidDataException();
            }
            if (block.GradientEndUnit < 1 || block.GradientEndUnit >= 48)
            {
                throw new InvalidDataException();
            }
            if (block.GradientStartUnit > block.GradientEndUnit)
            {
                throw new InvalidDataException();
            }
            if (block.GradientStartValue < 0 || block.GradientStartValue >= 32)
            {
                throw new InvalidDataException();
            }
            if (block.GradientEndValue < 0 || block.GradientEndValue >= 32)
            {
                throw new InvalidDataException();
            }
        }

        private static void ReadStereoParams(BitReader reader, Block block)
        {
            if (block.BlockType != BlockType.Stereo) return;

            block.PrimaryChannelIndex = reader.ReadInt(1);
            block.HasJointStereoSigns = reader.ReadBool();
            if (block.HasJointStereoSigns)
            {
                for (int i = block.StereoQuantizationUnit; i < block.QuantizationUnitCount; i++)
                {
                    block.JointStereoSigns[i] = reader.ReadInt(1);
                }
            }
            else
            {
                Array.Clear(block.JointStereoSigns, 0, block.JointStereoSigns.Length);
            }
        }

        private static void ReadExtensionParams(BitReader reader, Block block)
        {
            // ReSharper disable once RedundantAssignment
            int bexBand = 0;
            if (block.BandExtensionEnabled)
            {
                BandExtension.GetBexBandInfo(out bexBand, out _, out _, block.QuantizationUnitCount);
                if (block.BlockType == BlockType.Stereo)
                {
                    ReadHeader(block.Channels[1]);
                }
                else
                {
                    reader.Position += 1;
                }
            }
            block.HasExtensionData = reader.ReadBool();

            if (!block.HasExtensionData) return;
            if (!block.BandExtensionEnabled)
            {
                block.BexMode = reader.ReadInt(2);
                block.BexDataLength = reader.ReadInt(5);
                reader.Position += block.BexDataLength;
                return;
            }

            ReadHeader(block.Channels[0]);

            block.BexDataLength = reader.ReadInt(5);
            if (block.BexDataLength <= 0) return;
            int bexDataEnd = reader.Position + block.BexDataLength;

            ReadData(block.Channels[0]);

            if (block.BlockType == BlockType.Stereo)
            {
                ReadData(block.Channels[1]);
            }

            // Make sure we didn't read too many bits
            if (reader.Position > bexDataEnd)
            {
                throw new InvalidDataException();
            }

            void ReadHeader(Channel channel)
            {
                int bexMode = reader.ReadInt(2);
                channel.BexMode = bexBand > 2 ? bexMode : 4;
                channel.BexValueCount = BexEncodedValueCounts[channel.BexMode][bexBand];
            }

            void ReadData(Channel channel)
            {
                for (int i = 0; i < channel.BexValueCount; i++)
                {
                    int dataLength = BexDataLengths[channel.BexMode][bexBand][i];
                    channel.BexValues[i] = reader.ReadInt(dataLength);
                }
            }
        }

        private static void CalculateSpectrumCodebookIndex(Channel channel)
        {
            Array.Clear(channel.CodebookSet, 0, channel.CodebookSet.Length);
            int quantUnits = channel.CodedQuantUnits;
            int[] sf = channel.ScaleFactors;

            if (quantUnits <= 1) return;
            if (channel.Config.HighSampleRate) return;

            // Temporarily setting this value allows for simpler code by
            // making the last value a non-special case.
            int originalScaleTmp = sf[quantUnits];
            sf[quantUnits] = sf[quantUnits - 1];

            int avg = 0;
            if (quantUnits > 12)
            {
                for (int i = 0; i < 12; i++)
                {
                    avg += sf[i];
                }
                avg = (avg + 6) / 12;
            }

            for (int i = 8; i < quantUnits; i++)
            {
                int prevSf = sf[i - 1];
                int nextSf = sf[i + 1];
                int minSf = Math.Min(prevSf, nextSf);
                if (sf[i] - minSf >= 3 || sf[i] - prevSf + sf[i] - nextSf >= 3)
                {
                    channel.CodebookSet[i] = 1;
                }
            }

            for (int i = 12; i < quantUnits; i++)
            {
                if (channel.CodebookSet[i] == 0)
                {
                    int minSf = Math.Min(sf[i - 1], sf[i + 1]);
                    if (sf[i] - minSf >= 2 && sf[i] >= avg - (QuantUnitToCoeffCount[i] == 16 ? 1 : 0))
                    {
                        channel.CodebookSet[i] = 1;
                    }
                }
            }

            sf[quantUnits] = originalScaleTmp;
        }

        private static void ReadSpectra(BitReader reader, Channel channel)
        {
            int[] values = channel.SpectraValuesBuffer;
            Array.Clear(channel.QuantizedSpectra, 0, channel.QuantizedSpectra.Length);
            int maxHuffPrecision = MaxHuffPrecision(channel.Config.HighSampleRate);

            for (int i = 0; i < channel.CodedQuantUnits; i++)
            {
                int subbandCount = QuantUnitToCoeffCount[i];
                int precision = channel.Precisions[i] + 1;
                if (precision <= maxHuffPrecision)
                {
                    HuffmanCodebook huff = HuffmanSpectrum[channel.CodebookSet[i]][precision][QuantUnitToCodebookIndex[i]];
                    int groupCount = subbandCount >> huff.ValueCountPower;
                    for (int j = 0; j < groupCount; j++)
                    {
                        values[j] = ReadHuffmanValue(huff, reader);
                    }

                    DecodeHuffmanValues(channel.QuantizedSpectra, QuantUnitToCoeffIndex[i], subbandCount, huff, values);
                }
                else
                {
                    int subbandIndex = QuantUnitToCoeffIndex[i];
                    for (int j = subbandIndex; j < QuantUnitToCoeffIndex[i + 1]; j++)
                    {
                        channel.QuantizedSpectra[j] = reader.ReadSignedInt(precision);
                    }
                }
            }
        }

        private static void ReadSpectraFine(BitReader reader, Channel channel)
        {
            Array.Clear(channel.QuantizedSpectraFine, 0, channel.QuantizedSpectraFine.Length);

            for (int i = 0; i < channel.CodedQuantUnits; i++)
            {
                if (channel.PrecisionsFine[i] > 0)
                {
                    int overflowBits = channel.PrecisionsFine[i] + 1;
                    int startSubband = QuantUnitToCoeffIndex[i];
                    int endSubband = QuantUnitToCoeffIndex[i + 1];

                    for (int j = startSubband; j < endSubband; j++)
                    {
                        channel.QuantizedSpectraFine[j] = reader.ReadSignedInt(overflowBits);
                    }
                }
            }
        }

        private static void DecodeHuffmanValues(int[] spectrum, int index, int bandCount, HuffmanCodebook huff, int[] values)
        {
            int valueCount = bandCount >> huff.ValueCountPower;
            int mask = (1 << huff.ValueBits) - 1;

            for (int i = 0; i < valueCount; i++)
            {
                int value = values[i];
                for (int j = 0; j < huff.ValueCount; j++)
                {
                    spectrum[index++] = Bit.SignExtend32(value & mask, huff.ValueBits);
                    value >>= huff.ValueBits;
                }
            }
        }

        public static int ReadHuffmanValue(HuffmanCodebook huff, BitReader reader, bool signed = false)
        {
            int code = reader.PeekInt(huff.MaxBitSize);
            byte value = huff.Lookup[code];
            int bits = huff.Bits[value];
            reader.Position += bits;
            return signed ? Bit.SignExtend32(value, huff.ValueBits) : value;
        }

        private static void UnpackLfeBlock(BitReader reader, Block block)
        {
            Channel channel = block.Channels[0];
            block.QuantizationUnitCount = 2;

            DecodeLfeScaleFactors(reader, channel);
            CalculateLfePrecision(channel);
            channel.CodedQuantUnits = block.QuantizationUnitCount;
            ReadLfeSpectra(reader, channel);
        }

        private static void DecodeLfeScaleFactors(BitReader reader, Channel channel)
        {
            Array.Clear(channel.ScaleFactors, 0, channel.ScaleFactors.Length);
            for (int i = 0; i < channel.Block.QuantizationUnitCount; i++)
            {
                channel.ScaleFactors[i] = reader.ReadInt(5);
            }
        }

        private static void CalculateLfePrecision(Channel channel)
        {
            Block block = channel.Block;
            int precision = block.ReuseBandParams ? 8 : 4;
            for (int i = 0; i < block.QuantizationUnitCount; i++)
            {
                channel.Precisions[i] = precision;
                channel.PrecisionsFine[i] = 0;
            }
        }

        private static void ReadLfeSpectra(BitReader reader, Channel channel)
        {
            Array.Clear(channel.QuantizedSpectra, 0, channel.QuantizedSpectra.Length);

            for (int i = 0; i < channel.CodedQuantUnits; i++)
            {
                if (channel.Precisions[i] <= 0) continue;

                int precision = channel.Precisions[i] + 1;
                for (int j = QuantUnitToCoeffIndex[i]; j < QuantUnitToCoeffIndex[i + 1]; j++)
                {
                    channel.QuantizedSpectra[j] = reader.ReadSignedInt(precision);
                }
            }
        }
    }
}

// ===== Codecs/CodecParameters.cs =====
namespace VGAudio.Codecs
{
    public class CodecParameters
    {
        public IProgressReport Progress { get; set; }
        public int SampleCount { get; set; } = -1;

        public CodecParameters() { }

        protected CodecParameters(CodecParameters source)
        {
            if (source == null) return;
            Progress = source.Progress;
            SampleCount = source.SampleCount;
        }
    }
}

// ===== Codecs/Pcm8/Pcm8Codec.cs =====
namespace VGAudio.Codecs.Pcm8
{
    public static class Pcm8Codec
    {
        public static byte[] Encode(short[] array)
        {
            var output = new byte[array.Length];

            for (int i = 0; i < array.Length; i++)
            {
                output[i] = (byte)((array[i] + short.MaxValue + 1) >> 8);
            }

            return output;
        }

        public static short[] Decode(byte[] array)
        {
            var output = new short[array.Length];

            for (int i = 0; i < array.Length; i++)
            {
                output[i] = (short)((array[i] - 0x80) << 8);
            }

            return output;
        }

        public static byte[] EncodeSigned(short[] array)
        {
            var output = new byte[array.Length];

            for (int i = 0; i < array.Length; i++)
            {
                output[i] = (byte)(array[i] >> 8);
            }

            return output;
        }

        public static short[] DecodeSigned(byte[] array)
        {
            var output = new short[array.Length];

            for (int i = 0; i < array.Length; i++)
            {
                output[i] = (short)(array[i] << 8);
            }

            return output;
        }
    }
}

// ===== Containers/At9/At9Configuration.cs =====
namespace VGAudio.Containers.At9
{
    public class At9Configuration : Configuration
    {
    }
}

// ===== Containers/At9/At9DataChunk.cs =====
namespace VGAudio.Containers.At9
{
    using System.IO;
    using VGAudio.Codecs.Atrac9;
    using VGAudio.Utilities;
    using VGAudio.Utilities.Riff;
    internal class At9DataChunk : RiffSubChunk
    {
        public int FrameCount { get; set; }
        public byte[][] AudioData { get; set; }

        public At9DataChunk(RiffParser parser, BinaryReader reader) : base(reader)
        {
            // Do not trust the BlockAlign field in the fmt chunk to equal the superframe size.
            // Some AT9 files have an invalid number in there.
            // Calculate the size using the ATRAC9 DataConfig instead.

            At9WaveExtensible ext = parser.GetSubChunk<WaveFmtChunk>("fmt ")?.Ext as At9WaveExtensible ??
                                    throw new InvalidDataException("fmt chunk must come before data chunk");

            At9FactChunk fact = parser.GetSubChunk<At9FactChunk>("fact") ??
                       throw new InvalidDataException("fact chunk must come before data chunk");

            var config = new Atrac9Config(ext.ConfigData);
            FrameCount = (fact.SampleCount + fact.EncoderDelaySamples).DivideByRoundUp(config.SuperframeSamples);
            int dataSize = FrameCount * config.SuperframeBytes;

            if (dataSize > reader.BaseStream.Length - reader.BaseStream.Position)
            {
                throw new InvalidDataException("Required AT9 length is greater than the number of bytes remaining in the file.");
            }

            AudioData = reader.BaseStream.DeInterleave(dataSize, config.SuperframeBytes, FrameCount);
        }

        public static At9DataChunk ParseAt9(RiffParser parser, BinaryReader reader) => new At9DataChunk(parser, reader);
    }
}

// ===== Containers/At9/At9FactChunk.cs =====
namespace VGAudio.Containers.At9
{
    using System.IO;
    using VGAudio.Utilities.Riff;
    internal class At9FactChunk : WaveFactChunk
    {
        public int InputOverlapDelaySamples { get; set; }
        public int EncoderDelaySamples { get; set; }

        protected At9FactChunk(BinaryReader reader) : base(reader)
        {
            InputOverlapDelaySamples = reader.ReadInt32();
            EncoderDelaySamples = reader.ReadInt32();
        }

        public static At9FactChunk ParseAt9(RiffParser parser, BinaryReader reader) => new At9FactChunk(reader);
    }
}

// ===== Containers/At9/At9Reader.cs =====
namespace VGAudio.Containers.At9
{
    using System.IO;
    using System.Linq;
    using VGAudio.Codecs.Atrac9;
    using VGAudio.Formats;
    using VGAudio.Formats.Atrac9;
    using VGAudio.Utilities.Riff;
    public class At9Reader : AudioReader<At9Reader, At9Structure, At9Configuration>
    {
        protected override At9Structure ReadFile(Stream stream, bool readAudioData = true)
        {
            var structure = new At9Structure();
            var parser = new RiffParser { ReadDataChunk = readAudioData };
            parser.RegisterSubChunk("fact", At9FactChunk.ParseAt9);
            parser.RegisterSubChunk("data", At9DataChunk.ParseAt9);
            parser.FormatExtensibleParser = At9WaveExtensible.ParseAt9;
            parser.ParseRiff(stream);

            ValidateAt9File(parser);

            var fmt = parser.GetSubChunk<WaveFmtChunk>("fmt ");
            var ext = (At9WaveExtensible)fmt.Ext;
            var fact = parser.GetSubChunk<At9FactChunk>("fact");
            var data = parser.GetSubChunk<At9DataChunk>("data");
            var smpl = parser.GetSubChunk<WaveSmplChunk>("smpl");

            structure.Config = new Atrac9Config(ext.ConfigData);
            structure.SampleCount = fact.SampleCount;
            structure.EncoderDelay = fact.EncoderDelaySamples;
            structure.Version = ext.VersionInfo;
            structure.AudioData = data.AudioData;
            structure.SuperframeCount = data.FrameCount;

            if (smpl?.Loops?.FirstOrDefault() != null)
            {
                structure.LoopStart = smpl.Loops[0].Start - structure.EncoderDelay;
                structure.LoopEnd = smpl.Loops[0].End - structure.EncoderDelay;
                structure.Looping = structure.LoopEnd > structure.LoopStart;
            }

            return structure;
        }

        protected override IAudioFormat ToAudioStream(At9Structure structure) =>
            new Atrac9FormatBuilder(structure.AudioData, structure.Config, structure.SampleCount, structure.EncoderDelay)
                .WithLoop(structure.Looping, structure.LoopStart, structure.LoopEnd)
                .Build();

        private static void ValidateAt9File(RiffParser parser)
        {
            if (parser.RiffChunk.Type != "WAVE")
            {
                throw new InvalidDataException("Not a valid WAVE file");
            }

            WaveFmtChunk fmt = parser.GetSubChunk<WaveFmtChunk>("fmt ") ?? throw new InvalidDataException("File must have a valid fmt chunk");
            At9WaveExtensible ext = fmt.Ext as At9WaveExtensible ?? throw new InvalidDataException("File must have a format chunk extension");
            if (parser.GetSubChunk<At9FactChunk>("fact") == null) throw new InvalidDataException("File must have a valid fact chunk");
            if (parser.GetSubChunk<At9DataChunk>("data") == null) throw new InvalidDataException("File must have a valid data chunk");

            if (fmt.ChannelCount == 0) throw new InvalidDataException("Channel count must not be zero");

            if (ext.SubFormat != MediaSubtypes.MediaSubtypeAtrac9)
                throw new InvalidDataException($"Must contain ATRAC9 data. Has unsupported SubFormat {ext.SubFormat}");
        }
    }
}

// ===== Containers/At9/At9Structure.cs =====
namespace VGAudio.Containers.At9
{
    using VGAudio.Codecs.Atrac9;
    public class At9Structure
    {
        public Atrac9Config Config { get; set; }
        public byte[][] AudioData { get; set; }
        public int SampleCount { get; set; }
        public int Version { get; set; }
        public int EncoderDelay { get; set; }
        public int SuperframeCount { get; set; }

        public bool Looping { get; set; }
        public int LoopStart { get; set; }
        public int LoopEnd { get; set; }
    }
}

// ===== Containers/At9/At9WaveExtensible.cs =====
namespace VGAudio.Containers.At9
{
    using System.IO;
    using VGAudio.Utilities.Riff;
    internal class At9WaveExtensible : WaveFormatExtensible
    {
        public int VersionInfo { get; set; }
        public byte[] ConfigData { get; set; }
        public int Reserved { get; set; }

        protected At9WaveExtensible(BinaryReader reader) : base(reader)
        {
            VersionInfo = reader.ReadInt32();
            ConfigData = reader.ReadBytes(4);
            Reserved = reader.ReadInt32();
        }

        public static At9WaveExtensible ParseAt9(RiffParser parser, BinaryReader reader) =>
            new At9WaveExtensible(reader);
    }
}

// ===== Containers/AudioReader.cs =====
namespace VGAudio.Containers
{
    using System;
    using System.IO;
    using VGAudio.Formats;
    public abstract class AudioReader<TReader, TStructure, TConfig> : IAudioReader 
        where TReader : AudioReader<TReader, TStructure, TConfig>
        where TConfig : Configuration, new()
    {
        public IAudioFormat ReadFormat(Stream stream) => ReadStream(stream).AudioFormat;
        public IAudioFormat ReadFormat(byte[] file) => ReadByteArray(file).AudioFormat;

        public AudioData Read(Stream stream) => ReadStream(stream).Audio;
        public AudioData Read(byte[] file) => ReadByteArray(file).Audio;

        public AudioWithConfig ReadWithConfig(Stream stream) => ReadStream(stream);
        public AudioWithConfig ReadWithConfig(byte[] file) => ReadByteArray(file);

        public TStructure ReadMetadata(Stream stream) => ReadStructure(stream, false);

        protected virtual TConfig GetConfiguration(TStructure structure) => new TConfig();
        protected abstract TStructure ReadFile(Stream stream, bool readAudioData = true);
        protected abstract IAudioFormat ToAudioStream(TStructure structure);

        private AudioWithConfig ReadByteArray(byte[] file)
        {
            using (var stream = new MemoryStream(file))
            {
                return ReadStream(stream);
            }
        }

        private AudioWithConfig ReadStream(Stream stream)
        {
            TStructure structure = ReadStructure(stream);
            return new AudioWithConfig(ToAudioStream(structure), GetConfiguration(structure));
        }

        private TStructure ReadStructure(Stream stream, bool readAudioData = true)
        {
            if (!stream.CanSeek)
            {
                throw new NotSupportedException("A seekable stream is required");
            }

            return ReadFile(stream, readAudioData);
        }
    }
}

// ===== Containers/AudioWithConfig.cs =====
namespace VGAudio.Containers
{
    using VGAudio.Formats;
    public class AudioWithConfig
    {
        public AudioWithConfig(IAudioFormat audioFormat, Configuration configuration)
        {
            AudioFormat = audioFormat;
            Configuration = configuration;
        }

        public IAudioFormat AudioFormat { get; }
        public AudioData Audio => new AudioData(AudioFormat);
        public Configuration Configuration { get; }
    }
}

// ===== Containers/AudioWriter.cs =====
namespace VGAudio.Containers
{
    using System;
    using System.IO;
    using VGAudio.Formats;
    public abstract class AudioWriter<TWriter, TConfig> : IAudioWriter
        where TWriter : AudioWriter<TWriter, TConfig>
        where TConfig : Configuration, new()
    {
        public byte[] GetFile(IAudioFormat audio, Configuration configuration = null) => GetByteArray(new AudioData(audio), configuration as TConfig);
        public void WriteToStream(IAudioFormat audio, Stream stream, Configuration configuration = null) => WriteStream(new AudioData(audio), stream, configuration as TConfig);

        public byte[] GetFile(AudioData audio, Configuration configuration = null) => GetByteArray(audio, configuration as TConfig);
        public void WriteToStream(AudioData audio, Stream stream, Configuration configuration = null) => WriteStream(audio, stream, configuration as TConfig);

        protected AudioData AudioStream { get; set; }
        public TConfig Configuration { get; set; } = new TConfig();
        protected abstract int FileSize { get; }

        protected abstract void SetupWriter(AudioData audio);
        protected abstract void WriteStream(Stream stream);

        private byte[] GetByteArray(AudioData audio, TConfig configuration = null)
        {
            Configuration = configuration ?? Configuration;
            SetupWriter(audio);

            MemoryStream stream;
            byte[] file = null;

            if (FileSize == -1)
            {
                stream = new MemoryStream();
            }
            else
            {
                file = new byte[FileSize];
                stream = new MemoryStream(file);
            }

            WriteStream(stream);

            return FileSize == -1 ? stream.ToArray() : file;
        }

        private void WriteStream(AudioData audio, Stream stream, TConfig configuration = null)
        {
            Configuration = configuration ?? Configuration;
            SetupWriter(audio);
            if (stream.Length != FileSize && FileSize != -1)
            {
                try
                {
                    stream.SetLength(FileSize);
                }
                catch (NotSupportedException ex)
                {
                    throw new ArgumentException("Stream is too small.", nameof(stream), ex);
                }
            }

            WriteStream(stream);
        }
    }
}

// ===== Containers/Configuration.cs =====
namespace VGAudio.Containers
{
    using VGAudio.Formats;
    public class Configuration
    {
        public IProgressReport Progress { get; set; }
        /// <summary>
        /// If <c>true</c>, trims the output file length to the set LoopEnd.
        /// If <c>false</c> or if the <see cref="IAudioFormat"/> does not loop,
        /// the output file is not trimmed.
        /// Default is <c>true</c>.
        /// </summary>
        public bool TrimFile { get; set; } = true;
    }
}

// ===== Containers/IAudioReader.cs =====
namespace VGAudio.Containers
{
    using System.IO;
    using VGAudio.Formats;
    public interface IAudioReader
    {
        IAudioFormat ReadFormat(Stream stream);
        IAudioFormat ReadFormat(byte[] file);
        AudioData Read(Stream stream);
        AudioData Read(byte[] file);
        AudioWithConfig ReadWithConfig(Stream stream);
        AudioWithConfig ReadWithConfig(byte[] file);
    }
}

// ===== Containers/IAudioWriter.cs =====
namespace VGAudio.Containers
{
    using System.IO;
    using VGAudio.Formats;
    public interface IAudioWriter
    {
        void WriteToStream(IAudioFormat audio, Stream stream, Configuration configuration = null);
        byte[] GetFile(IAudioFormat audio, Configuration configuration = null);

        void WriteToStream(AudioData audio, Stream stream, Configuration configuration = null);
        byte[] GetFile(AudioData audio, Configuration configuration = null);
    }
}

// ===== Containers/Wave/WaveCodec.cs =====
namespace VGAudio.Containers.Wave
{
    /// <summary>
    /// The different audio codecs used in Wave files.
    /// </summary>
    public enum WaveCodec
    {
        /// <summary>
        /// 16-bit PCM.
        /// </summary>
        Pcm16Bit,
        /// <summary>
        /// 8-bit PCM.
        /// </summary>
        Pcm8Bit
    }
}

// ===== Containers/Wave/WaveConfiguration.cs =====
namespace VGAudio.Containers.Wave
{
    public class WaveConfiguration : Configuration
    {
        public WaveCodec Codec { get; set; }
    }
}

// ===== Containers/Wave/WaveReader.cs =====
namespace VGAudio.Containers.Wave
{
    using System.IO;
    using System.Linq;
    using VGAudio.Formats;
    using VGAudio.Formats.Pcm16;
    using VGAudio.Formats.Pcm8;
    using VGAudio.Utilities;
    using VGAudio.Utilities.Riff;
    public class WaveReader : AudioReader<WaveReader, WaveStructure, WaveConfiguration>
    {
        protected override WaveStructure ReadFile(Stream stream, bool readAudioData = true)
        {
            var structure = new WaveStructure();
            var parser = new RiffParser { ReadDataChunk = readAudioData };
            parser.ParseRiff(stream);

            ValidateWaveFile(parser);

            var fmt = parser.GetSubChunk<WaveFmtChunk>("fmt ");
            var data = parser.GetSubChunk<WaveDataChunk>("data");
            var smpl = parser.GetSubChunk<WaveSmplChunk>("smpl");

            int bytesPerSample = fmt.BitsPerSample.DivideByRoundUp(8);
            structure.RiffSubChunks = parser.GetAllSubChunks();
            structure.SampleCount = data.SubChunkSize / bytesPerSample / fmt.ChannelCount;
            structure.SampleRate = fmt.SampleRate;
            structure.BitsPerSample = fmt.BitsPerSample;
            structure.ChannelCount = fmt.ChannelCount;

            if (smpl?.Loops?.FirstOrDefault() != null)
            {
                structure.LoopStart = smpl.Loops[0].Start;
                structure.LoopEnd = smpl.Loops[0].End;
                structure.Looping = structure.LoopEnd > structure.LoopStart;
            }

            if (!readAudioData) return structure;

            switch (fmt.BitsPerSample)
            {
                case 16:
                    structure.AudioData16 = data.Data.InterleavedByteToShort(fmt.ChannelCount);
                    break;
                case 8:
                    structure.AudioData8 = data.Data.DeInterleave(bytesPerSample, fmt.ChannelCount);
                    break;
            }
            return structure;
        }

        protected override IAudioFormat ToAudioStream(WaveStructure structure)
        {
            switch (structure.BitsPerSample)
            {
                case 16:
                    return new Pcm16FormatBuilder(structure.AudioData16, structure.SampleRate)
                        .WithLoop(structure.Looping, structure.LoopStart, structure.LoopEnd)
                        .Build();
                case 8:
                    return new Pcm8FormatBuilder(structure.AudioData8, structure.SampleRate)
                        .WithLoop(structure.Looping, structure.LoopStart, structure.LoopEnd)
                        .Build();
                default:
                    return null;
            }
        }

        private static void ValidateWaveFile(RiffParser parser)
        {
            if (parser.RiffChunk.Type != "WAVE")
            {
                throw new InvalidDataException("Not a valid WAVE file");
            }

            WaveFmtChunk fmt = parser.GetSubChunk<WaveFmtChunk>("fmt ") ?? throw new InvalidDataException("File must have a valid fmt chunk");
            if (parser.GetSubChunk<WaveDataChunk>("data") == null) throw new InvalidDataException("File must have a valid data chunk");

            int bytesPerSample = fmt.BitsPerSample.DivideByRoundUp(8);

            if (fmt.FormatTag != WaveFormatTags.WaveFormatPcm && fmt.FormatTag != WaveFormatTags.WaveFormatExtensible)
                throw new InvalidDataException($"Must contain PCM data. Has unsupported format {fmt.FormatTag}");

            if (fmt.BitsPerSample != 16 && fmt.BitsPerSample != 8)
                throw new InvalidDataException($"Must have 8 or 16 bits per sample, not {fmt.BitsPerSample} bits per sample");

            if (fmt.ChannelCount == 0) throw new InvalidDataException("Channel count must not be zero");

            if (fmt.BlockAlign != bytesPerSample * fmt.ChannelCount)
                throw new InvalidDataException("File has invalid block alignment");

            if (fmt.Ext != null && fmt.Ext.SubFormat != MediaSubtypes.MediaSubtypePcm)
                throw new InvalidDataException($"Must contain PCM data. Has unsupported SubFormat {fmt.Ext.SubFormat}");
        }
    }
}

// ===== Containers/Wave/WaveStructure.cs =====
namespace VGAudio.Containers.Wave
{
    using System.Collections.Generic;
    using VGAudio.Utilities.Riff;
    /// <summary>
    /// Defines the structure and metadata
    /// of a WAVE file
    /// </summary>
    public class WaveStructure
    {
        public List<RiffSubChunk> RiffSubChunks { get; set; }

        /// <summary>The number of channels in the WAVE file.</summary>
        public int ChannelCount { get; set; }

        /// <summary>The audio sample rate.</summary>
        public int SampleRate { get; set; }

        /// <summary>The number of bits per audio sample.</summary>
        public int BitsPerSample { get; set; }

        /// <summary>The number of samples in the audio file.</summary>
        public int SampleCount { get; set; }

        /// <summary>This flag is set if the file loops.</summary>
        public bool Looping { get; set; }

        /// <summary>The loop start position in samples.</summary>
        public int LoopStart { get; set; }

        /// <summary>The loop end position in samples.</summary>
        public int LoopEnd { get; set; }

        public short[][] AudioData16 { get; set; }
        public byte[][] AudioData8 { get; set; }
    }
}

// ===== Containers/Wave/WaveWriter.cs =====
namespace VGAudio.Containers.Wave
{
    using System.IO;
    using VGAudio.Codecs;
    using VGAudio.Formats;
    using VGAudio.Formats.Pcm16;
    using VGAudio.Formats.Pcm8;
    using VGAudio.Utilities;
    using VGAudio.Utilities.Riff;
    using static VGAudio.Utilities.Helpers;
    public class WaveWriter : AudioWriter<WaveWriter, WaveConfiguration>
    {
        private Pcm16Format Pcm16 { get; set; }
        private Pcm8Format Pcm8 { get; set; }
        private IAudioFormat AudioFormat { get; set; }

        private WaveCodec Codec => Configuration.Codec;
        private int ChannelCount => AudioFormat.ChannelCount;
        private int SampleCount => AudioFormat.SampleCount;
        private int SampleRate => AudioFormat.SampleRate;
        private bool Looping => AudioFormat.Looping;
        private int LoopStart => AudioFormat.LoopStart;
        private int LoopEnd => AudioFormat.LoopEnd;
        protected override int FileSize => 8 + RiffChunkSize;
        private int RiffChunkSize => 4 + 8 + FmtChunkSize + 8 + DataChunkSize
            + (Looping ? 8 + SmplChunkSize : 0);
        private int FmtChunkSize => ChannelCount > 2 ? 40 : 16;
        private int DataChunkSize => ChannelCount * SampleCount * BytesPerSample;
        private int SmplChunkSize => 0x3c;

        private int BitDepth => Configuration.Codec == WaveCodec.Pcm16Bit ? 16 : 8;
        private int BytesPerSample => BitDepth.DivideByRoundUp(8);
        private int BytesPerSecond => SampleRate * BytesPerSample * ChannelCount;
        private int BlockAlign => BytesPerSample * ChannelCount;

        protected override void SetupWriter(AudioData audio)
        {
            var parameters = new CodecParameters { Progress = Configuration.Progress };

            switch (Codec)
            {
                case WaveCodec.Pcm16Bit:
                    Pcm16 = audio.GetFormat<Pcm16Format>(parameters);
                    AudioFormat = Pcm16;
                    break;
                case WaveCodec.Pcm8Bit:
                    Pcm8 = audio.GetFormat<Pcm8Format>(parameters);
                    AudioFormat = Pcm8;
                    break;
            }
        }

        protected override void WriteStream(Stream stream)
        {
            using (BinaryWriter writer = GetBinaryWriter(stream, Endianness.LittleEndian))
            {
                stream.Position = 0;
                WriteRiffHeader(writer);
                WriteFmtChunk(writer);
                if (Looping)
                    WriteSmplChunk(writer);
                WriteDataChunk(writer);
            }
        }

        private void WriteRiffHeader(BinaryWriter writer)
        {
            writer.WriteUTF8("RIFF");
            writer.Write(RiffChunkSize);
            writer.WriteUTF8("WAVE");
        }

        private void WriteFmtChunk(BinaryWriter writer)
        {
            // Every chunk should be 2-byte aligned
            writer.BaseStream.Position += writer.BaseStream.Position & 1;
            writer.WriteUTF8("fmt ");
            writer.Write(FmtChunkSize);
            writer.Write((short)(ChannelCount > 2 ? WaveFormatTags.WaveFormatExtensible : WaveFormatTags.WaveFormatPcm));
            writer.Write((short)ChannelCount);
            writer.Write(SampleRate);
            writer.Write(BytesPerSecond);
            writer.Write((short)BlockAlign);
            writer.Write((short)BitDepth);

            if (ChannelCount > 2)
            {
                writer.Write((short)22);
                writer.Write((short)BitDepth);
                writer.Write(GetChannelMask(ChannelCount));
                writer.Write(MediaSubtypes.MediaSubtypePcm.ToByteArray());
            }
        }

        private void WriteDataChunk(BinaryWriter writer)
        {
            writer.BaseStream.Position += writer.BaseStream.Position & 1;
            writer.WriteUTF8("data");
            writer.Write(DataChunkSize);

            switch (Codec)
            {
                case WaveCodec.Pcm16Bit:
                    byte[] audioData = Pcm16.Channels.ShortToInterleavedByte();
                    writer.BaseStream.Write(audioData, 0, audioData.Length);
                    break;
                case WaveCodec.Pcm8Bit:
                    Pcm8.Channels.Interleave(writer.BaseStream, BytesPerSample);
                    break;
            }
        }

        private void WriteSmplChunk(BinaryWriter writer)
        {
            writer.BaseStream.Position += writer.BaseStream.Position & 1;
            writer.WriteUTF8("smpl");
            writer.Write(SmplChunkSize);
            for (int i = 0; i < 7; i++)
                writer.Write(0);
            writer.Write(1);
            for (int i = 0; i < 3; i++)
                writer.Write(0);
            writer.Write(LoopStart);
            writer.Write(LoopEnd);
            writer.Write(0);
            writer.Write(0);
        }

        private static int GetChannelMask(int channelCount)
        {
            //Nothing special about these masks. I just choose
            //whatever channel combinations seemed okay.
            switch (channelCount)
            {
                case 4:
                    return 0x0033;
                case 5:
                    return 0x0133;
                case 6:
                    return 0x0633;
                case 7:
                    return 0x01f3;
                case 8:
                    return 0x06f3;
                default:
                    return (1 << channelCount) - 1;
            }
        }
    }
}

// ===== Formats/Atrac9/Atrac9Format.cs =====
namespace VGAudio.Formats.Atrac9
{
    using System;
    using VGAudio.Codecs;
    using VGAudio.Codecs.Atrac9;
    using VGAudio.Formats.Pcm16;
    using static VGAudio.Utilities.Helpers;
    public class Atrac9Format : AudioFormatBase<Atrac9Format, Atrac9FormatBuilder, Atrac9Parameters>
    {
        public byte[][] AudioData { get; }
        public Atrac9Config Config { get; }
        public int EncoderDelay { get; }

        internal Atrac9Format(Atrac9FormatBuilder b) : base(b)
        {
            AudioData = b.AudioData;
            Config = b.Config;
            EncoderDelay = b.EncoderDelay;
        }

        public override Pcm16Format ToPcm16() => ToPcm16(null);
        public override Pcm16Format ToPcm16(CodecParameters config)
        {
            short[][] audio = Decode(config);

            return new Pcm16FormatBuilder(audio, SampleRate)
                .WithLoop(Looping, UnalignedLoopStart, UnalignedLoopEnd)
                .Build();
        }

        private short[][] Decode(CodecParameters parameters)
        {
            IProgressReport progress = parameters?.Progress;
            progress?.SetTotal(AudioData.Length);

            var decoder = new Atrac9Decoder();
            decoder.Initialize(Config.ConfigData);
            Atrac9Config config = decoder.Config;
            var pcmOut = CreateJaggedArray<short[][]>(config.ChannelCount, SampleCount);
            var pcmBuffer = CreateJaggedArray<short[][]>(config.ChannelCount, config.SuperframeSamples);

            for (int i = 0; i < AudioData.Length; i++)
            {
                decoder.Decode(AudioData[i], pcmBuffer);
                CopyBuffer(pcmBuffer, pcmOut, EncoderDelay, i);
                progress?.ReportAdd(1);
            }
            return pcmOut;
        }

        private static void CopyBuffer(short[][] bufferIn, short[][] bufferOut, int startIndex, int bufferIndex)
        {
            if (bufferIn == null || bufferOut == null || bufferIn.Length == 0 || bufferOut.Length == 0)
            {
                throw new ArgumentException(
                    $"{nameof(bufferIn)} and {nameof(bufferOut)} must be non-null with a length greater than 0");
            }

            int bufferLength = bufferIn[0].Length;
            int outLength = bufferOut[0].Length;

            int currentIndex = bufferIndex * bufferLength - startIndex;
            int remainingElements = Math.Min(outLength - currentIndex, outLength);
            int srcStart = Clamp(0 - currentIndex, 0, bufferLength);
            int destStart = Math.Max(currentIndex, 0);

            int length = Math.Min(bufferLength - srcStart, remainingElements);
            if (length <= 0) return;

            for (int c = 0; c < bufferOut.Length; c++)
            {
                Array.Copy(bufferIn[c], srcStart, bufferOut[c], destStart, length);
            }
        }

        public override Atrac9Format EncodeFromPcm16(Pcm16Format pcm16)
        {
            throw new NotImplementedException();
        }

        public override Atrac9FormatBuilder GetCloneBuilder()
        {
            throw new NotImplementedException();
        }

        protected override Atrac9Format AddInternal(Atrac9Format format)
        {
            throw new NotImplementedException();
        }

        protected override Atrac9Format GetChannelsInternal(int[] channelRange)
        {
            throw new NotImplementedException();
        }
    }
}

// ===== Formats/Atrac9/Atrac9FormatBuilder.cs =====
namespace VGAudio.Formats.Atrac9
{
    using System;
    using VGAudio.Codecs.Atrac9;
    public class Atrac9FormatBuilder : AudioFormatBaseBuilder<Atrac9Format, Atrac9FormatBuilder, Atrac9Parameters>
    {
        public Atrac9Config Config { get; }
        public byte[][] AudioData { get; }
        public override int ChannelCount => Config.ChannelCount;
        public int EncoderDelay { get; }

        public Atrac9FormatBuilder(byte[][] audioData, Atrac9Config config, int sampleCount, int encoderDelay)
        {
            AudioData = audioData ?? throw new ArgumentNullException(nameof(audioData));
            Config = config ?? throw new ArgumentNullException(nameof(config));
            SampleRate = config.SampleRate;
            SampleCount = sampleCount;
            EncoderDelay = encoderDelay;
        }

        public override Atrac9Format Build() => new Atrac9Format(this);
    }
}

// ===== Formats/AudioData.cs =====
namespace VGAudio.Formats
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using VGAudio.Codecs;
    using VGAudio.Formats.Pcm16;
    public class AudioData
    {
        private Dictionary<Type, IAudioFormat> Formats { get; } = new Dictionary<Type, IAudioFormat>();

        private void AddFormat(IAudioFormat format) => Formats[format.GetType()] = format;

        public AudioData(IAudioFormat audioFormat)
        {
            AddFormat(audioFormat);
        }

        public T GetFormat<T>(CodecParameters configuration = null) where T : class, IAudioFormat, new()
        {
            var format = GetAudioFormat<T>();

            if (format != null)
            {
                return format;
            }

            CreatePcm16(configuration);
            CreateFormat<T>(configuration);

            return GetAudioFormat<T>();
        }

        public IEnumerable<IAudioFormat> GetAllFormats() => Formats.Values;

        public IEnumerable<Type> ListAvailableFormats() => Formats.Keys;

        public void SetLoop(bool loop, int loopStart, int loopEnd)
        {
            foreach (Type format in Formats.Keys.ToList())
            {
                Formats[format] = Formats[format].WithLoop(loop, loopStart, loopEnd);
            }
        }
        public void SetLoop(bool loop)
        {
            foreach (Type format in Formats.Keys.ToList())
            {
                Formats[format] = Formats[format].WithLoop(loop);
            }
        }

        public static AudioData Combine(params AudioData[] audio)
        {
            if (audio == null || audio.Length <= 0 || audio.Any(x => x == null))
                throw new ArgumentException("Audio cannot be null, empty, or have any null elements");

            List<Type> commonTypes = audio
                .Select(x => x.ListAvailableFormats())
                .Aggregate((x, y) => x.Intersect(y))
                .ToList();

            Type formatToUse;

            if (commonTypes.Count == 0 || commonTypes.Count == 1 && commonTypes.Contains(typeof(Pcm16Format)))
            {
                formatToUse = typeof(Pcm16Format);
                foreach (AudioData a in audio)
                {
                    a.CreatePcm16();
                }
            }
            else
            {
                formatToUse = commonTypes.First(x => x != typeof(Pcm16Format));
            }

            IAudioFormat combined = audio[0].Formats[formatToUse];

            foreach (IAudioFormat format in audio.Select(x => x.Formats[formatToUse]).Skip(1))
            {
                if (combined.TryAdd(format, out combined) == false)
                {
                    throw new ArgumentException("Audio streams cannot be added together");
                }
            }

            return new AudioData(combined);
        }

        private T GetAudioFormat<T>() where T : class, IAudioFormat
        {
            Formats.TryGetValue(typeof(T), out IAudioFormat format);

            return (T)format;
        }

        private void CreateFormat<T>(CodecParameters configuration = null) where T : class, IAudioFormat, new()
        {
            var pcm = GetAudioFormat<Pcm16Format>();
            AddFormat(new T().EncodeFromPcm16(pcm, configuration));
        }

        private void CreatePcm16(CodecParameters configuration = null)
        {
            if (GetAudioFormat<Pcm16Format>() == null)
            {
                AddFormat(Formats.First().Value.ToPcm16(configuration));
            }
        }
    }
}

// ===== Formats/AudioFormatBase.cs =====
namespace VGAudio.Formats
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using VGAudio.Codecs;
    using VGAudio.Formats.Pcm16;
    public abstract class AudioFormatBase<TFormat, TBuilder, TConfig> : IAudioFormat
        where TFormat : AudioFormatBase<TFormat, TBuilder, TConfig>
        where TBuilder : AudioFormatBaseBuilder<TFormat, TBuilder, TConfig>
        where TConfig : CodecParameters, new()
    {
        private readonly List<AudioTrack> _tracks;
        public int SampleRate { get; }
        public int ChannelCount { get; }
        public int UnalignedSampleCount { get; }
        public int UnalignedLoopStart { get; }
        public int UnalignedLoopEnd { get; }
        public virtual int SampleCount => UnalignedSampleCount;
        public virtual int LoopStart => UnalignedLoopStart;
        public virtual int LoopEnd => UnalignedLoopEnd;
        public bool Looping { get; }
        public List<AudioTrack> Tracks { get; }

        IAudioFormat IAudioFormat.EncodeFromPcm16(Pcm16Format pcm16) => EncodeFromPcm16(pcm16);
        IAudioFormat IAudioFormat.EncodeFromPcm16(Pcm16Format pcm16, CodecParameters config) => EncodeFromPcm16(pcm16, GetDerivedParameters(config));
        IAudioFormat IAudioFormat.GetChannels(params int[] channelRange) => GetChannels(channelRange);
        IAudioFormat IAudioFormat.WithLoop(bool loop, int loopStart, int loopEnd) => WithLoop(loop, loopStart, loopEnd);
        IAudioFormat IAudioFormat.WithLoop(bool loop) => WithLoop(loop);

        public abstract Pcm16Format ToPcm16();
        public virtual Pcm16Format ToPcm16(CodecParameters config) => ToPcm16();
        public virtual Pcm16Format ToPcm16(TConfig config) => ToPcm16((CodecParameters)config);
        public abstract TFormat EncodeFromPcm16(Pcm16Format pcm16);
        public virtual TFormat EncodeFromPcm16(Pcm16Format pcm16, TConfig config) => EncodeFromPcm16(pcm16);

        protected AudioFormatBase() { }
        protected AudioFormatBase(TBuilder builder)
        {
            UnalignedSampleCount = builder.SampleCount;
            SampleRate = builder.SampleRate;
            ChannelCount = builder.ChannelCount;
            Looping = builder.Looping;
            UnalignedLoopStart = builder.LoopStart;
            UnalignedLoopEnd = builder.LoopEnd;
            _tracks = builder.Tracks;
            Tracks = _tracks != null && _tracks.Count > 0 ? _tracks : AudioTrack.GetDefaultTrackList(ChannelCount).ToList();
        }

        public TFormat GetChannels(params int[] channelRange)
        {
            if (channelRange == null)
                throw new ArgumentNullException(nameof(channelRange));

            return GetChannelsInternal(channelRange);
        }

        protected abstract TFormat GetChannelsInternal(int[] channelRange);

        public virtual TFormat WithLoop(bool loop) => GetCloneBuilder().WithLoop(loop).Build();
        public virtual TFormat WithLoop(bool loop, int loopStart, int loopEnd) =>
            GetCloneBuilder().WithLoop(loop, loopStart, loopEnd).Build();

        public bool TryAdd(IAudioFormat format, out IAudioFormat result)
        {
            result = null;
            var castFormat = format as TFormat;
            if (castFormat == null) return false;
            try
            {
                result = Add(castFormat);
            }
            catch
            {
                return false;
            }
            return true;
        }

        public virtual TFormat Add(TFormat format)
        {
            if (format.UnalignedSampleCount != UnalignedSampleCount)
            {
                throw new ArgumentException("Only audio streams of the same length can be added to each other.");
            }

            return AddInternal(format);
        }

        protected abstract TFormat AddInternal(TFormat format);
        public abstract TBuilder GetCloneBuilder();

        protected TBuilder GetCloneBuilderBase(TBuilder builder)
        {
            builder.SampleCount = UnalignedSampleCount;
            builder.SampleRate = SampleRate;
            builder.Looping = Looping;
            builder.LoopStart = UnalignedLoopStart;
            builder.LoopEnd = UnalignedLoopEnd;
            builder.Tracks = _tracks;
            return builder;
        }

        private TConfig GetDerivedParameters(CodecParameters param)
        {
            if (param == null) return null;
            var config = param as TConfig;
            if (config != null) return config;

            return new TConfig
            {
                SampleCount = param.SampleCount,
                Progress = param.Progress
            };
        }
    }
}

// ===== Formats/AudioFormatBaseBuilder.cs =====
namespace VGAudio.Formats
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using VGAudio.Codecs;
    public abstract class AudioFormatBaseBuilder<TFormat, TBuilder, TConfig>
        where TFormat : AudioFormatBase<TFormat, TBuilder, TConfig>
        where TBuilder : AudioFormatBaseBuilder<TFormat, TBuilder, TConfig>
        where TConfig : CodecParameters, new()
    {
        public abstract int ChannelCount { get; }
        protected internal bool Looping { get; set; }
        protected internal int LoopStart { get; set; }
        protected internal int LoopEnd { get; set; }
        protected internal int SampleCount { get; set; }
        protected internal int SampleRate { get; set; }
        protected internal List<AudioTrack> Tracks { get; set; }

        public abstract TFormat Build();

        public virtual TBuilder WithLoop(bool loop, int loopStart, int loopEnd)
        {
            if (!loop)
            {
                return WithLoop(false);
            }

            if (loopStart < 0 || loopStart > SampleCount)
            {
                throw new ArgumentOutOfRangeException(nameof(loopStart), loopStart, "Loop points must be less than the number of samples and non-negative.");
            }

            if (loopEnd < 0 || loopEnd > SampleCount)
            {
                throw new ArgumentOutOfRangeException(nameof(loopEnd), loopEnd, "Loop points must be less than the number of samples and non-negative.");
            }

            if (loopEnd < loopStart)
            {
                throw new ArgumentOutOfRangeException(nameof(loopEnd), loopEnd, "The loop end must be greater than the loop start");
            }

            Looping = true;
            LoopStart = loopStart;
            LoopEnd = loopEnd;

            return this as TBuilder;
        }

        public virtual TBuilder WithLoop(bool loop)
        {
            Looping = loop;
            LoopStart = 0;
            LoopEnd = loop ? SampleCount : 0;
            return this as TBuilder;
        }

        public TBuilder WithTracks(IEnumerable<AudioTrack> tracks)
        {
            Tracks = tracks?.ToList();
            return this as TBuilder;
        }
    }
}

// ===== Formats/AudioTrack.cs =====
namespace VGAudio.Formats
{
    using System;
    using System.Collections.Generic;
    using VGAudio.Utilities;
    /// <summary>
    /// Defines an audio track in an audio stream.
    /// Each track is composed of one or two channels.
    /// </summary>
    public class AudioTrack
    {
        public AudioTrack(int channelCount, int channelLeft, int channelRight, int panning, int volume)
        {
            ChannelCount = channelCount;
            ChannelLeft = channelLeft;
            ChannelRight = channelRight;
            Panning = panning;
            Volume = volume;
        }

        public AudioTrack(int channelCount, int channelLeft, int channelRight)
        {
            ChannelCount = channelCount;
            ChannelLeft = channelLeft;
            ChannelRight = channelRight;
        }

        public AudioTrack() { }

        /// <summary>
        /// The volume of the track. Ranges from
        /// 0 to 127 (0x7f).
        /// </summary>
        public int Volume { get; set; } = 0x7f;

        /// <summary>
        /// The panning of the track. Ranges from
        /// 0 (Completely to the left) to 127 (0x7f)
        /// (Completely to the right) with the center
        /// at 64 (0x40).
        /// </summary>
        public int Panning { get; set; } = 0x40;

        /// <summary>
        /// The number of channels in the track.
        /// If <c>1</c>, only <see cref="ChannelLeft"/>
        /// will be used for the mono track.
        /// If <c>2</c>, both <see cref="ChannelLeft"/>
        /// and <see cref="ChannelRight"/> will be used.
        /// </summary>
        public int ChannelCount { get; set; }

        /// <summary>
        /// The zero-based ID of the left channel in a stereo
        /// track, or the only channel in a mono track.
        /// </summary>
        public int ChannelLeft { get; set; }

        /// <summary>
        /// The zero-based ID of the right channel in
        /// a stereo track.
        /// </summary>
        public int ChannelRight { get; set; }

        public int SurroundPanning { get; set; }
        public int Flags { get; set; }

        public static IEnumerable<AudioTrack> GetDefaultTrackList(int channelCount)
        {
            int trackCount = channelCount.DivideByRoundUp(2);
            for (int i = 0; i < trackCount; i++)
            {
                int trackChannelCount = Math.Min(channelCount - i * 2, 2);
                yield return new AudioTrack
                {
                    ChannelCount = trackChannelCount,
                    ChannelLeft = i * 2,
                    ChannelRight = trackChannelCount >= 2 ? i * 2 + 1 : 0
                };
            }
        }
    }
}

// ===== Formats/IAudioFormat.cs =====
namespace VGAudio.Formats
{
    using VGAudio.Codecs;
    using VGAudio.Formats.Pcm16;
    public interface IAudioFormat
    {
        int SampleCount { get; }
        int SampleRate { get; }
        int ChannelCount { get; }
        int LoopStart { get; }
        int LoopEnd { get; }
        bool Looping { get; }

        IAudioFormat WithLoop(bool loop, int loopStart, int loopEnd);
        IAudioFormat WithLoop(bool loop);
        Pcm16Format ToPcm16();
        Pcm16Format ToPcm16(CodecParameters config);
        IAudioFormat EncodeFromPcm16(Pcm16Format pcm16);
        IAudioFormat EncodeFromPcm16(Pcm16Format pcm16, CodecParameters config);
        IAudioFormat GetChannels(params int[] channelRange);
        bool TryAdd(IAudioFormat format, out IAudioFormat result);
    }
}

// ===== Formats/Pcm16/Pcm16Format.cs =====
namespace VGAudio.Formats.Pcm16
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using VGAudio.Codecs;
    /// <summary>
    /// A 16-bit PCM audio stream.
    /// The stream can contain any number of individual channels.
    /// </summary>
    public class Pcm16Format : AudioFormatBase<Pcm16Format, Pcm16FormatBuilder, CodecParameters>
    {
        public short[][] Channels { get; }

        public Pcm16Format() => Channels = new short[0][];
        public Pcm16Format(short[][] channels, int sampleRate) : this(new Pcm16FormatBuilder(channels, sampleRate)) { }
        internal Pcm16Format(Pcm16FormatBuilder b) : base(b) => Channels = b.Channels;

        public override Pcm16Format ToPcm16() => GetCloneBuilder().Build();
        public override Pcm16Format EncodeFromPcm16(Pcm16Format pcm16) => pcm16.GetCloneBuilder().Build();

        protected override Pcm16Format AddInternal(Pcm16Format pcm16)
        {
            Pcm16FormatBuilder copy = GetCloneBuilder();
            copy.Channels = Channels.Concat(pcm16.Channels).ToArray();
            return copy.Build();
        }

        protected override Pcm16Format GetChannelsInternal(int[] channelRange)
        {
            var channels = new List<short[]>();

            foreach (int i in channelRange)
            {
                if (i < 0 || i >= Channels.Length)
                    throw new ArgumentException($"Channel {i} does not exist.", nameof(channelRange));
                channels.Add(Channels[i]);
            }

            Pcm16FormatBuilder copy = GetCloneBuilder();
            copy.Channels = channels.ToArray();
            return copy.Build();
        }

        public static Pcm16FormatBuilder GetBuilder(short[][] channels, int sampleRate) => new Pcm16FormatBuilder(channels, sampleRate);
        public override Pcm16FormatBuilder GetCloneBuilder() => GetCloneBuilderBase(new Pcm16FormatBuilder(Channels, SampleRate));

        
    }
}

// ===== Formats/Pcm16/Pcm16FormatBuilder.cs =====
namespace VGAudio.Formats.Pcm16
{
    using System.IO;
    using System.Linq;
    using VGAudio.Codecs;
    public class Pcm16FormatBuilder : AudioFormatBaseBuilder<Pcm16Format, Pcm16FormatBuilder, CodecParameters>
    {
        public short[][] Channels { get; set; }
        public override int ChannelCount => Channels.Length;

        public Pcm16FormatBuilder(short[][] channels, int sampleRate)
        {
            if (channels == null || channels.Length < 1)
                throw new InvalidDataException("Channels parameter cannot be empty or null");

            Channels = channels.ToArray();
            SampleCount = Channels[0]?.Length ?? 0;
            SampleRate = sampleRate;

            foreach (short[] channel in Channels)
            {
                if (channel == null)
                    throw new InvalidDataException("All provided channels must be non-null");

                if (channel.Length != SampleCount)
                    throw new InvalidDataException("All channels must have the same sample count");
            }
        }

        public override Pcm16Format Build() => new Pcm16Format(this);
    }
}

// ===== Formats/Pcm8/Pcm8Format.cs =====
namespace VGAudio.Formats.Pcm8
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using VGAudio.Codecs;
    using VGAudio.Codecs.Pcm8;
    using VGAudio.Formats.Pcm16;
    public class Pcm8Format : AudioFormatBase<Pcm8Format, Pcm8FormatBuilder, CodecParameters>
    {
        public byte[][] Channels { get; }
        public virtual bool Signed { get; } = false;

        public Pcm8Format() => Channels = new byte[0][];
        public Pcm8Format(byte[][] channels, int sampleRate) : this(new Pcm8FormatBuilder(channels, sampleRate)) { }
        internal Pcm8Format(Pcm8FormatBuilder b) : base(b) => Channels = b.Channels;

        public override Pcm16Format ToPcm16()
        {
            var channels = new short[ChannelCount][];

            for (int i = 0; i < ChannelCount; i++)
            {
                channels[i] = Signed ? Pcm8Codec.DecodeSigned(Channels[i]) : Pcm8Codec.Decode(Channels[i]);
            }

            return new Pcm16FormatBuilder(channels, SampleRate)
                .WithLoop(Looping, LoopStart, LoopEnd)
                .WithTracks(Tracks)
                .Build();
        }

        public override Pcm8Format EncodeFromPcm16(Pcm16Format pcm16)
        {
            var channels = new byte[pcm16.ChannelCount][];

            for (int i = 0; i < pcm16.ChannelCount; i++)
            {
                channels[i] = Signed ? Pcm8Codec.EncodeSigned(pcm16.Channels[i]) : Pcm8Codec.Encode(pcm16.Channels[i]);
            }

            return new Pcm8FormatBuilder(channels, pcm16.SampleRate, Signed)
                .WithLoop(pcm16.Looping, pcm16.LoopStart, pcm16.LoopEnd)
                .WithTracks(pcm16.Tracks)
                .Build();
        }

        protected override Pcm8Format AddInternal(Pcm8Format pcm8)
        {
            Pcm8FormatBuilder copy = GetCloneBuilder();
            copy.Channels = Channels.Concat(pcm8.Channels).ToArray();
            return copy.Build();
        }

        protected override Pcm8Format GetChannelsInternal(int[] channelRange)
        {
            var channels = new List<byte[]>();

            foreach (int i in channelRange)
            {
                if (i < 0 || i >= Channels.Length)
                    throw new ArgumentException($"Channel {i} does not exist.", nameof(channelRange));
                channels.Add(Channels[i]);
            }

            Pcm8FormatBuilder copy = GetCloneBuilder();
            copy.Channels = channels.ToArray();
            return copy.Build();
        }

        public static Pcm8FormatBuilder GetBuilder(byte[][] channels, int sampleRate) => new Pcm8FormatBuilder(channels, sampleRate);
        public override Pcm8FormatBuilder GetCloneBuilder() => GetCloneBuilderBase(new Pcm8FormatBuilder(Channels, SampleRate));
    }
}

// ===== Formats/Pcm8/Pcm8FormatBuilder.cs =====
namespace VGAudio.Formats.Pcm8
{
    using System.IO;
    using System.Linq;
    using VGAudio.Codecs;
    public class Pcm8FormatBuilder : AudioFormatBaseBuilder<Pcm8Format, Pcm8FormatBuilder, CodecParameters>
    {
        public byte[][] Channels { get; set; }
        public bool Signed { get; set; }
        public override int ChannelCount => Channels.Length;

        public Pcm8FormatBuilder(byte[][] channels, int sampleRate, bool signed = false)
        {
            if (channels == null || channels.Length < 1)
                throw new InvalidDataException("Channels parameter cannot be empty or null");

            Channels = channels.ToArray();
            SampleCount = Channels[0]?.Length ?? 0;
            SampleRate = sampleRate;
            Signed = signed;

            foreach (byte[] channel in Channels)
            {
                if (channel == null)
                    throw new InvalidDataException("All provided channels must be non-null");

                if (channel.Length != SampleCount)
                    throw new InvalidDataException("All channels must have the same sample count");
            }
        }

        public override Pcm8Format Build() => Signed ? new Pcm8SignedFormat(this) : new Pcm8Format(this);
    }
}

// ===== Formats/Pcm8/Pcm8SignedFormat.cs =====
namespace VGAudio.Formats.Pcm8
{
    public class Pcm8SignedFormat : Pcm8Format
    {
        public override bool Signed { get; } = true;
        public Pcm8SignedFormat() { }
        public Pcm8SignedFormat(byte[][] channels, int sampleRate) : base(new Pcm8FormatBuilder(channels, sampleRate)) { }
        internal Pcm8SignedFormat(Pcm8FormatBuilder b) : base(b) { }
    }
}

// ===== IProgressReport.cs =====
namespace VGAudio
{
    public interface IProgressReport
    {
        /// <summary>
        /// Sets the current value of the <see cref="IProgressReport"/> to <paramref name="value"/>.
        /// </summary>
        /// <param name="value">The value to set.</param>
        void Report(int value);

        /// <summary>
        /// Adds <paramref name="value"/> to the current value of the <see cref="IProgressReport"/>.
        /// </summary>
        /// <param name="value">The amount to add.</param>
        void ReportAdd(int value);

        /// <summary>
        /// Sets the maximum value of the <see cref="IProgressReport"/> to <paramref name="value"/>.
        /// </summary>
        /// <param name="value">The maximum value to set.</param>
        void SetTotal(int value);

        /// <summary>
        /// Logs a message to the <see cref="IProgressReport"/> object.
        /// </summary>
        /// <param name="message">The message to output.</param>
        void LogMessage(string message);
    }
}

// ===== Utilities/ArrayUnpacker.cs =====
namespace VGAudio.Utilities
{
    using System;
    using System.IO;
    using System.IO.Compression;
    using System.Runtime.InteropServices;
    public static class ArrayUnpacker
    {
        public static Array[] UnpackArrays(byte[] packedArrays)
        {
            packedArrays = TryDecompress(packedArrays);

            using (var stream = new MemoryStream(packedArrays))
            using (var reader = new BinaryReader(stream))
            {
                int compressed = reader.ReadByte();
                int version = reader.ReadByte();
                if (compressed != 0 || version != 0) throw new InvalidDataException();

                int count = reader.ReadUInt16();
                var arrays = new Array[count];

                for (int i = 0; i < count; i++)
                {
                    byte id = reader.ReadByte();
                    byte type = reader.ReadByte();
                    Type outType = TypeLookup[Helpers.GetHighNibble(type)];
                    byte rank = Helpers.GetLowNibble(type);
                    arrays[id] = UnpackArray(reader, outType, rank);
                }

                return arrays;
            }
        }

        private static Array UnpackArray(BinaryReader reader, Type outType, int rank)
        {
            byte modeType = reader.ReadByte();
            if (modeType == byte.MaxValue) return null;

            byte mode = Helpers.GetHighNibble(modeType);
            Type storedType = TypeLookup[Helpers.GetLowNibble(modeType)];
            Type elementType = Arrays.MakeJaggedArrayType(outType, rank - 1);

            switch (mode)
            {
                case 0:
                    {
                        int length = reader.ReadUInt16();

                        if (rank == 1)
                        {
                            return ReadArray(reader, storedType, elementType, length);
                        }

                        Array array = Array.CreateInstance(elementType, length);

                        for (int i = 0; i < length; i++)
                        {
                            array.SetValue(UnpackArray(reader, outType, rank - 1), i);
                        }

                        return array;
                    }
                case 1:
                    {
                        var dimensions = new int[rank];

                        for (int d = 0; d < dimensions.Length; d++)
                        {
                            dimensions[d] = reader.ReadUInt16();
                        }

                        return UnpackInternal(elementType, storedType, reader, 0, dimensions);
                    }
                case 2:
                    {
                        int length = reader.ReadUInt16();
                        var lengths = new int[length];

                        for (int i = 0; i < length; i++)
                        {
                            lengths[i] = reader.ReadUInt16();
                        }

                        Array array = Array.CreateInstance(elementType, length);

                        for (int i = 0; i < length; i++)
                        {
                            array.SetValue(ReadArray(reader, storedType, outType, lengths[i]), i);
                        }

                        return array;
                    }

                default:
                    throw new InvalidDataException();
            }
        }

        private static Array ReadArray(BinaryReader reader, Type storedType, Type outType, int length)
        {
            if (length == ushort.MaxValue) return null;

            int lengthBytes = length * Marshal.SizeOf(storedType);
            Array array = Array.CreateInstance(storedType, length);
            byte[] bytes = reader.ReadBytes(lengthBytes);
            Buffer.BlockCopy(bytes, 0, array, 0, lengthBytes);

            return storedType == outType ? array : CastArray(array, outType);
        }

        private static Array CastArray(Array inArray, Type outType)
        {
            Array outArray = Array.CreateInstance(outType, inArray.Length);

            for (int i = 0; i < inArray.Length; i++)
            {
                object inValue = inArray.GetValue(i);
                object outValue = Convert.ChangeType(inValue, outType);
                outArray.SetValue(outValue, i);
            }
            return outArray;
        }

        private static byte[] TryDecompress(byte[] data)
        {
            bool compressed = data[0] == 1;
            if (compressed)
            {
                int decompressedLength = BitConverter.ToInt32(data, 1);
                data = Inflate(data, 5, decompressedLength);
            }
            return data;
        }

        private static byte[] Inflate(byte[] compressed, int startIndex, int length)
        {
            var inflatedBytes = new byte[length];
            using (var stream = new MemoryStream(compressed))
            {
                stream.Position = startIndex;
                using (var deflate = new DeflateStream(stream, CompressionMode.Decompress))
                {
                    // PS5PKGReader patch: DeflateStream.Read may return fewer bytes than requested on .NET Core+, keep reading until the buffer is full
                    int totalRead = 0;
                    while (totalRead < length)
                    {
                        int read = deflate.Read(inflatedBytes, totalRead, length - totalRead);
                        if (read <= 0) break;
                        totalRead += read;
                    }
                }
            }

            return inflatedBytes;
        }

        private static Array UnpackInternal(Type outType, Type storedType, BinaryReader reader, int depth, int[] dimensions)
        {
            if (depth >= dimensions.Length) return null;
            if (depth == dimensions.Length - 1)
            {
                return ReadArray(reader, storedType, outType, dimensions[depth]);
            }

            Array array = Array.CreateInstance(outType, dimensions[depth]);

            for (int i = 0; i < dimensions[depth]; i++)
            {
                array.SetValue(UnpackInternal(outType.GetElementType(), storedType, reader, depth + 1, dimensions), i);
            }

            return array;
        }

        private static readonly Type[] TypeLookup =
        {
            typeof(byte),
            typeof(sbyte),
            typeof(char),
            typeof(short),
            typeof(ushort),
            typeof(int),
            typeof(uint),
            typeof(long),
            typeof(ulong),
            typeof(float),
            typeof(double)
        };
    }
}

// ===== Utilities/Arrays.cs =====
namespace VGAudio.Utilities
{
    using System;
    public static class Arrays
    {
        public static T[] Generate<T>(int count, Func<int, T> elementGenerator)
        {
            var table = new T[count];
            for (int i = 0; i < count; i++)
            {
                table[i] = elementGenerator(i);
            }
            return table;
        }

        public static void GetJaggedArrayInfo(Type type, out Type baseType, out int rank)
        {
            rank = -1;
            baseType = type;

            while (type != null)
            {
                baseType = type;
                type = type.GetElementType();
                rank++;
            }
        }

        public static Type MakeJaggedArrayType(Type elementType, int rank)
        {
            Type type = elementType;
            for (int i = 0; i < rank; i++)
            {
                type = type.MakeArrayType();
            }
            return type;
        }
    }
}

// ===== Utilities/BinaryReaderBE.cs =====
namespace VGAudio.Utilities
{
    using System;
    using System.IO;
    using System.Text;
    public class BinaryReaderBE : BinaryReader
    {
        public BinaryReaderBE(Stream input) : base(input) { }

        public BinaryReaderBE(Stream input, Encoding encoding, bool leaveOpen) : base(input, encoding, leaveOpen) { }

        private readonly byte[] _bufferIn = new byte[8];
        private readonly byte[] _bufferOut = new byte[8];

        public override short ReadInt16() => Byte.ByteSwap(base.ReadInt16());
        public override ushort ReadUInt16() => Byte.ByteSwap(base.ReadUInt16());

        public override int ReadInt32() => Byte.ByteSwap(base.ReadInt32());
        public override uint ReadUInt32() => Byte.ByteSwap(base.ReadUInt32());

        public override long ReadInt64() => Byte.ByteSwap(base.ReadInt64());
        public override ulong ReadUInt64() => Byte.ByteSwap(base.ReadUInt64());

        public override float ReadSingle()
        {
            BaseStream.Read(_bufferIn, 0, 4);

            _bufferOut[0] = _bufferIn[3];
            _bufferOut[1] = _bufferIn[2];
            _bufferOut[2] = _bufferIn[1];
            _bufferOut[3] = _bufferIn[0];

            return BitConverter.ToSingle(_bufferOut, 0);
        }

        public override double ReadDouble() => BitConverter.Int64BitsToDouble(ReadInt64());
    }
}

// ===== Utilities/BinaryWriterBE.cs =====
namespace VGAudio.Utilities
{
    using System;
    using System.IO;
    using System.Text;
    public class BinaryWriterBE : BinaryWriter
    {
        public BinaryWriterBE(Stream input) : base(input) { }

        public BinaryWriterBE(Stream output, Encoding encoding, bool leaveOpen) : base(output, encoding, leaveOpen) { }

        private readonly byte[] _buffer = new byte[8];

        public override void Write(short value) => base.Write(Byte.ByteSwap(value));
        public override void Write(ushort value) => base.Write(Byte.ByteSwap(value));

        public override void Write(int value) => base.Write(Byte.ByteSwap(value));
        public override void Write(uint value) => base.Write(Byte.ByteSwap(value));

        public override void Write(long value) => base.Write(Byte.ByteSwap(value));
        public override void Write(ulong value) => base.Write(Byte.ByteSwap(value));

        public override void Write(float value)
        {
            byte[] valueBytes = BitConverter.GetBytes(value);

            _buffer[0] = valueBytes[3];
            _buffer[1] = valueBytes[2];
            _buffer[2] = valueBytes[1];
            _buffer[3] = valueBytes[0];

            OutStream.Write(_buffer, 0, 4);
        }

        public override void Write(double value) => Write(BitConverter.DoubleToInt64Bits(value));
    }
}

// ===== Utilities/Bit.cs =====
namespace VGAudio.Utilities
{
    public static class Bit
    {
        public static uint BitReverse32(uint value)
        {
            value = ((value & 0xaaaaaaaa) >> 1) | ((value & 0x55555555) << 1);
            value = ((value & 0xcccccccc) >> 2) | ((value & 0x33333333) << 2);
            value = ((value & 0xf0f0f0f0) >> 4) | ((value & 0x0f0f0f0f) << 4);
            value = ((value & 0xff00ff00) >> 8) | ((value & 0x00ff00ff) << 8);
            return (value >> 16) | (value << 16);
        }
        public static int BitReverse32(int value) => (int)BitReverse32((uint)value);
        public static uint BitReverse32(uint value, int bitCount) => BitReverse32(value) >> (32 - bitCount);
        public static int BitReverse32(int value, int bitCount) => (int) BitReverse32((uint) value, bitCount);

        public static byte BitReverse8(byte value)
        {
            return (byte)(((value * 0x80200802ul) & 0x0884422110ul) * 0x0101010101ul >> 32);
        }

        public static int SignExtend32(int value, int bits)
        {
            int shift = 8 * sizeof(int) - bits;
            return (value << shift) >> shift;
        }
    }
}

// ===== Utilities/BitReader.cs =====
namespace VGAudio.Utilities
{
    using System;
    using System.Diagnostics;
    public class BitReader
    {
        public byte[] Buffer { get; private set; }
        public int LengthBits { get; private set; }
        public int Position { get; set; }
        public int Remaining => LengthBits - Position;

        public BitReader(byte[] buffer) => SetBuffer(buffer);

        public void SetBuffer(byte[] buffer)
        {
            Buffer = buffer;
            LengthBits = Buffer?.Length * 8 ?? 0;
            Position = 0;
        }

        public int ReadInt(int bitCount)
        {
            int value = PeekInt(bitCount);
            Position += bitCount;
            return value;
        }

        public int ReadSignedInt(int bitCount)
        {
            int value = PeekInt(bitCount);
            Position += bitCount;
            return Bit.SignExtend32(value, bitCount);
        }

        public bool ReadBool() => ReadInt(1) == 1;

        public int ReadOffsetBinary(int bitCount, OffsetBias bias)
        {
            int offset = (1 << (bitCount - 1)) - (int)bias;
            int value = PeekInt(bitCount) - offset;
            Position += bitCount;
            return value;
        }

        public void AlignPosition(int multiple)
        {
            Position = Helpers.GetNextMultiple(Position, multiple);
        }

        public int PeekInt(int bitCount)
        {
            Debug.Assert(bitCount >= 0 && bitCount <= 32);

            if (bitCount > Remaining)
            {
                if (Position >= LengthBits) return 0;

                int extraBits = bitCount - Remaining;
                return PeekIntFallback(Remaining) << extraBits;
            }

            int byteIndex = Position / 8;
            int bitIndex = Position % 8;

            if (bitCount <= 9 && Remaining >= 16)
            {
                int value = Buffer[byteIndex] << 8 | Buffer[byteIndex + 1];
                value &= 0xFFFF >> bitIndex;
                value >>= 16 - bitCount - bitIndex;
                return value;
            }

            if (bitCount <= 17 && Remaining >= 24)
            {
                int value = Buffer[byteIndex] << 16 | Buffer[byteIndex + 1] << 8 | Buffer[byteIndex + 2];
                value &= 0xFFFFFF >> bitIndex;
                value >>= 24 - bitCount - bitIndex;
                return value;
            }

            if (bitCount <= 25 && Remaining >= 32)
            {
                int value = Buffer[byteIndex] << 24 | Buffer[byteIndex + 1] << 16 | Buffer[byteIndex + 2] << 8 | Buffer[byteIndex + 3];
                value &= (int)(0xFFFFFFFF >> bitIndex);
                value >>= 32 - bitCount - bitIndex;
                return value;
            }
            return PeekIntFallback(bitCount);
        }

        private int PeekIntFallback(int bitCount)
        {
            int value = 0;
            int byteIndex = Position / 8;
            int bitIndex = Position % 8;

            while (bitCount > 0)
            {
                if (bitIndex >= 8)
                {
                    bitIndex = 0;
                    byteIndex++;
                }

                int bitsToRead = Math.Min(bitCount, 8 - bitIndex);
                int mask = 0xFF >> bitIndex;
                int currentByte = (mask & Buffer[byteIndex]) >> (8 - bitIndex - bitsToRead);

                value = (value << bitsToRead) | currentByte;
                bitIndex += bitsToRead;
                bitCount -= bitsToRead;
            }
            return value;
        }

        /// <summary>
        /// Specifies the bias of an offset binary value. A positive bias can represent one more
        /// positive value than negative value, and a negative bias can represent one more
        /// negative value than positive value.
        /// </summary>
        /// <remarks>Example:
        /// A 4-bit offset binary value with a positive bias can store
        /// the values 8 through -7 inclusive.
        /// A 4-bit offset binary value with a negative bias can store
        /// the values 7 through -8 inclusive.</remarks>
        public enum OffsetBias
        {
            Positive = 1,
            Negative = 0
        }
    }
}

// ===== Utilities/BitWriter.cs =====
namespace VGAudio.Utilities
{
    using System;
    using System.Diagnostics;
    public class BitWriter
    {
        public byte[] Buffer { get; }
        public int LengthBits { get; }
        public int Position { get; set; }
        public int Remaining => LengthBits - Position;

        public BitWriter(byte[] buffer)
        {
            Buffer = buffer;
            LengthBits = Buffer.Length * 8;
        }

        public void AlignPosition(int multiple)
        {
            int newPosition = Helpers.GetNextMultiple(Position, multiple);
            int bits = newPosition - Position;
            Write(0, bits);
        }

        public void Write(int value, int bitCount)
        {
            Debug.Assert(bitCount >= 0 && bitCount <= 32);

            if (bitCount > Remaining)
            {
                throw new InvalidOperationException("Not enough bits left in output buffer");
            }

            int byteIndex = Position / 8;
            int bitIndex = Position % 8;

            if (bitCount <= 9 && Remaining >= 16)
            {
                int outValue = ((value << (16 - bitCount)) & 0xFFFF) >> bitIndex;

                Buffer[byteIndex] |= (byte)(outValue >> 8);
                Buffer[byteIndex + 1] = (byte)outValue;
            }

            else if (bitCount <= 17 && Remaining >= 24)
            {
                int outValue = ((value << (24 - bitCount)) & 0xFFFFFF) >> bitIndex;

                Buffer[byteIndex] |= (byte)(outValue >> 16);
                Buffer[byteIndex + 1] = (byte)(outValue >> 8);
                Buffer[byteIndex + 2] = (byte)outValue;
            }

            else if (bitCount <= 25 && Remaining >= 32)
            {
                int outValue = (int)(((value << (32 - bitCount)) & 0xFFFFFFFF) >> bitIndex);

                Buffer[byteIndex] |= (byte)(outValue >> 24);
                Buffer[byteIndex + 1] = (byte)(outValue >> 16);
                Buffer[byteIndex + 2] = (byte)(outValue >> 8);
                Buffer[byteIndex + 3] = (byte)outValue;
            }
            else
            {
                WriteFallback(value, bitCount);
            }

            Position += bitCount;
        }

        private void WriteFallback(int value, int bitCount)
        {
            int byteIndex = Position / 8;
            int bitIndex = Position % 8;

            while (bitCount > 0)
            {
                if (bitIndex >= 8)
                {
                    bitIndex = 0;
                    byteIndex++;
                }

                int toShift = 8 - bitIndex - bitCount;
                int shifted = toShift < 0 ? value >> -toShift : value << toShift;
                int bitsToWrite = Math.Min(bitCount, 8 - bitIndex);

                int mask = ((1 << bitsToWrite) - 1) << 8 - bitIndex - bitsToWrite;
                int outByte = Buffer[byteIndex] & ~mask;
                outByte |= shifted & mask;
                Buffer[byteIndex] = (byte)outByte;

                bitIndex += bitsToWrite;
                bitCount -= bitsToWrite;
            }
        }
    }
}

// ===== Utilities/Byte.cs =====
namespace VGAudio.Utilities
{
    public static class Byte
    {
        public static short ByteSwap(short value) => (short)ByteSwap((ushort)value);
        public static int ByteSwap(int value) => (int)ByteSwap((uint)value);
        public static long ByteSwap(long value) => (long)ByteSwap((ulong)value);

        public static ushort ByteSwap(ushort value)
        {
            return (ushort)((value >> 8) | (value << 8));
        }
        
        public static uint ByteSwap(uint value)
        {
            value = (value >> 16) | (value << 16);
            return ((value & 0xFF00FF00) >> 8) | ((value & 0x00FF00FF) << 8);
        }

        public static ulong ByteSwap(ulong value)
        {
            value = (value >> 32) | (value << 32);
            value = ((value & 0xFFFF0000FFFF0000) >> 16) | ((value & 0x0000FFFF0000FFFF) << 16);
            return ((value & 0xFF00FF00FF00FF00) >> 8) | ((value & 0x00FF00FF00FF00FF) << 8);
        }
    }
}

// ===== Utilities/Crc16.cs =====
namespace VGAudio.Utilities
{
    public class Crc16
    {
        private ushort[] Table { get; }

        public Crc16(ushort polynomial)
        {
            Table = GenerateTable(polynomial);
        }

        public ushort Compute(byte[] data, int size)
        {
            ushort crc = 0;
            for (int i = 0; i < size; i++)
                crc = (ushort)((crc << 8) ^ Table[(crc >> 8) ^ data[i]]);
            return crc;
        }

        private static ushort[] GenerateTable(ushort polynomial)
        {
            var table = new ushort[256];
            for (int i = 0; i < table.Length; i++)
            {
                ushort curByte = (ushort)(i << 8);

                for (byte j = 0; j < 8; j++)
                {
                    bool xorFlag = (curByte & 0x8000) != 0;
                    curByte <<= 1;
                    if (xorFlag) curByte ^= polynomial;
                }

                table[i] = curByte;
            }

            return table;
        }
    }
}

// ===== Utilities/Endianness.cs =====
namespace VGAudio.Utilities
{
    public enum Endianness
    {
        BigEndian,
        LittleEndian
    }
}

// ===== Utilities/Extensions.cs =====
namespace VGAudio.Utilities
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    public static class Extensions
    {
        public static byte[] ToByteArray(this short[] array, Endianness endianness = Endianness.LittleEndian)
        {
            var output = new byte[array.Length * 2];
            if (endianness == Endianness.LittleEndian)
            {
                Buffer.BlockCopy(array, 0, output, 0, output.Length);
            }
            else
            {
                for (int i = 0; i < array.Length; i++)
                {
                    output[i * 2] = (byte)(array[i] >> 8);
                    output[i * 2 + 1] = (byte)array[i];
                }
            }
            return output;
        }

        public static short[] ToShortArray(this byte[] array, Endianness endianness = Endianness.LittleEndian)
        {
            int length = array.Length.DivideByRoundUp(2);
            var output = new short[length];

            if (endianness == Endianness.LittleEndian)
            {
                Buffer.BlockCopy(array, 0, output, 0, array.Length);
            }
            else
            {
                for (int i = 0; i < length; i++)
                {
                    output[i] = (short)((array[i * 2] << 8) | array[i * 2 + 1]);
                }
            }

            return output;
        }

        public static string ReadUTF8(this BinaryReader reader, int size)
        {
            return Encoding.UTF8.GetString(reader.ReadBytes(size), 0, size);
        }

        public static void WriteUTF8(this BinaryWriter writer, string value)
        {
            byte[] text = Encoding.UTF8.GetBytes(value);
            writer.Write(text);
        }

        public static string ReadUTF8Z(this BinaryReader reader)
        {
            long start = reader.BaseStream.Position;

            // Read until we hit the end of the stream (-1) or a zero
            while (reader.BaseStream.ReadByte() - 1 > 0) { }

            int size = (int)(reader.BaseStream.Position - start - 1);
            reader.BaseStream.Position = start;

            string text = reader.ReadUTF8(size);
            reader.BaseStream.Position++; // Skip the null byte
            return text;
        }

        public static void WriteUTF8Z(this BinaryWriter writer, string value)
        {
            writer.WriteUTF8(value);
            writer.WriteUTF8("\0");
        }

        public static bool Eof(this BinaryReader reader) => reader.BaseStream.Position >= reader.BaseStream.Length;

        public static void Expect(this BinaryReader reader, params int[] expected)
        {
            long offset = reader.BaseStream.Position;
            int actual = reader.ReadInt32();
            if (!expected.Contains(actual))
            {
                throw new InvalidDataException(
                    $"Expected {(expected.Length > 1 ? "one of: " : "")}" +
                    $"{expected.ToDelimitedString()}, but got {actual} at offset 0x{offset:X}");
            }
        }

        public static void Expect(this BinaryReader reader, params short[] expected)
        {
            long offset = reader.BaseStream.Position;
            short actual = reader.ReadInt16();
            if (!expected.Contains(actual))
            {
                throw new InvalidDataException(
                    $"Expected {(expected.Length > 1 ? "one of: " : "")}" +
                    $"{expected.ToDelimitedString()}, but got {actual} at offset 0x{offset:X}");
            }
        }

        public static void Expect(this BinaryReader reader, params ushort[] expected)
        {
            long offset = reader.BaseStream.Position;
            ushort actual = reader.ReadUInt16();
            if (!expected.Contains(actual))
            {
                throw new InvalidDataException(
                    $"Expected {(expected.Length > 1 ? "one of: " : "")}" +
                    $"{expected.ToDelimitedString()}, but got {actual} at offset 0x{offset:X}");
            }
        }

        public static void Expect(this BinaryReader reader, params byte[] expected)
        {
            long offset = reader.BaseStream.Position;
            byte actual = reader.ReadByte();
            if (!expected.Contains(actual))
            {
                throw new InvalidDataException(
                    $"Expected {(expected.Length > 1 ? "one of: " : "")}" +
                    $"{expected.ToDelimitedString()}, but got {actual} at offset 0x{offset:X}");
            }
        }

        public static string ToDelimitedString<T>(this IList<T> items)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < items.Count; i++)
            {
                if (i != 0)
                {
                    sb.Append(", ");
                }
                sb.Append(items[i]);
            }
            return sb.ToString();
        }

        public static int DivideByRoundUp(this int value, int divisor) => (int)Math.Ceiling((double)value / divisor);
        public static int DivideBy2RoundUp(this int value) => (value / 2) + (value & 1);
    }
}

// ===== Utilities/Helpers.cs =====
namespace VGAudio.Utilities
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Runtime.CompilerServices;
    using System.Text;
    public static class Helpers
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Clamp(int value, int min, int max)
        {
            if (value < min)
                return min;
            if (value > max)
                return max;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double Clamp(double value, double min, double max)
        {
            if (value < min)
                return min;
            if (value > max)
                return max;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static short Clamp16(int value)
        {
            if (value > short.MaxValue)
                return short.MaxValue;
            if (value < short.MinValue)
                return short.MinValue;
            return (short)value;
        }

        public static sbyte Clamp4(int value)
        {
            if (value > 7)
                return 7;
            if (value < -8)
                return -8;
            return (sbyte)value;
        }

        private static readonly sbyte[] SignedNibbles = { 0, 1, 2, 3, 4, 5, 6, 7, -8, -7, -6, -5, -4, -3, -2, -1 };

        public static byte GetHighNibble(byte value) => (byte)((value >> 4) & 0xF);
        public static byte GetLowNibble(byte value) => (byte)(value & 0xF);

        public static sbyte GetHighNibbleSigned(byte value) => SignedNibbles[(value >> 4) & 0xF];
        public static sbyte GetLowNibbleSigned(byte value) => SignedNibbles[value & 0xF];

        public static byte CombineNibbles(int high, int low) => (byte)((high << 4) | (low & 0xF));

        public static int BitCount(int v) => BitCount(unchecked((uint)v));
        public static int BitCount(uint v)
        {
            unchecked
            {
                v = v - ((v >> 1) & 0x55555555);
                v = (v & 0x33333333) + ((v >> 2) & 0x33333333);
                return (int)((v + (v >> 4) & 0xF0F0F0F) * 0x1010101) >> 24;
            }
        }

        public static int GetNextMultiple(int value, int multiple)
        {
            if (multiple <= 0)
                return value;

            if (value % multiple == 0)
                return value;

            return value + multiple - value % multiple;
        }

        public static bool LoopPointsAreAligned(int loopStart, int alignmentMultiple)
            => !(alignmentMultiple != 0 && loopStart % alignmentMultiple != 0);

        public static BinaryReader GetBinaryReader(Stream stream, Endianness endianness) =>
            endianness == Endianness.LittleEndian
                ? new BinaryReader(stream, Encoding.UTF8, true)
                : new BinaryReaderBE(stream, Encoding.UTF8, true);

        public static BinaryWriter GetBinaryWriter(Stream stream, Endianness endianness) =>
            endianness == Endianness.LittleEndian
                ? new BinaryWriter(stream, Encoding.UTF8, true)
                : new BinaryWriterBE(stream, Encoding.UTF8, true);

        public static T CreateJaggedArray<T>(params int[] lengths)
        {
            return (T)InitializeJaggedArray(typeof(T).GetElementType(), 0, lengths);
        }

        private static object InitializeJaggedArray(Type type, int index, int[] lengths)
        {
            Array array = Array.CreateInstance(type, lengths[index]);

            Type elementType = type.GetElementType();
            if (elementType == null) return array;

            for (int i = 0; i < lengths[index]; i++)
            {
                array.SetValue(InitializeJaggedArray(elementType, index + 1, lengths), i);
            }

            return array;
        }

        public static int[] GetPrimes(int maxPrime)
        {
            int max = maxPrime / 2;
            var sieve = new byte[max];

            for (int i = 3; i * i < maxPrime; i += 2)
            {
                if (sieve[i >> 1] != 0) continue;
                for (int j = i * i; j < maxPrime; j += i * 2)
                {
                    sieve[j >> 1] = 1;
                }
            }

            var primes = new List<int> { 2 };
            for (int i = 1; i < max; i++)
            {
                if (sieve[i] == 0)
                {
                    primes.Add(i * 2 + 1);
                }
            }

            return primes.ToArray();
        }

        /// <summary>
        /// Returns the floor of the base 2 logarithm of a specified number.
        /// </summary>
        /// <param name="value">The number whose logarithm is to be found.</param>
        /// <returns>The floor of the base 2 logarithm of <paramref name="value"/>.</returns>
        public static int Log2(int value)
        {
            value |= value >> 1;
            value |= value >> 2;
            value |= value >> 4;
            value |= value >> 8;
            value |= value >> 16;

            return MultiplyDeBruijnBitPosition[(uint)(value * 0x07C4ACDDU) >> 27];
        }

        private static readonly int[] MultiplyDeBruijnBitPosition =
        {
            0, 9, 1, 10, 13, 21, 2, 29, 11, 14, 16, 18, 22, 25, 3, 30,
            8, 12, 20, 28, 15, 17, 24, 7, 19, 27, 23, 6, 26, 5, 4, 31
        };
    }
}

// ===== Utilities/Interleave.cs =====
namespace VGAudio.Utilities
{
    using System;
    using System.IO;
    using System.Linq;
    public static class InterleaveExtensions
    {
        public static T[] Interleave<T>(this T[][] inputs, int interleaveSize, int outputSize = -1)
        {
            int inputSize = inputs[0].Length;
            if (outputSize == -1)
                outputSize = inputSize;

            if (inputs.Any(x => x.Length != inputSize))
                throw new ArgumentOutOfRangeException(nameof(inputs), "Inputs must be of equal length");

            int inputCount = inputs.Length;
            int inBlockCount = inputSize.DivideByRoundUp(interleaveSize);
            int outBlockCount = outputSize.DivideByRoundUp(interleaveSize);
            int lastInputInterleaveSize = inputSize - (inBlockCount - 1) * interleaveSize;
            int lastOutputInterleaveSize = outputSize - (outBlockCount - 1) * interleaveSize;
            int blocksToCopy = Math.Min(inBlockCount, outBlockCount);

            var output = new T[outputSize * inputCount];

            for (int b = 0; b < blocksToCopy; b++)
            {
                int currentInputInterleaveSize = b == inBlockCount - 1 ? lastInputInterleaveSize : interleaveSize;
                int currentOutputInterleaveSize = b == outBlockCount - 1 ? lastOutputInterleaveSize : interleaveSize;
                int bytesToCopy = Math.Min(currentInputInterleaveSize, currentOutputInterleaveSize);

                for (int i = 0; i < inputCount; i++)
                {
                    Array.Copy(inputs[i], interleaveSize * b, output,
                        interleaveSize * b * inputCount + currentOutputInterleaveSize * i, bytesToCopy);
                }
            }

            return output;
        }

        public static void Interleave(this byte[][] inputs, Stream output, int interleaveSize, int outputSize = -1)
        {
            int inputSize = inputs[0].Length;
            if (outputSize == -1)
                outputSize = inputSize;

            if (inputs.Any(x => x.Length != inputSize))
                throw new ArgumentOutOfRangeException(nameof(inputs), "Inputs must be of equal length");

            int inputCount = inputs.Length;
            int inBlockCount = inputSize.DivideByRoundUp(interleaveSize);
            int outBlockCount = outputSize.DivideByRoundUp(interleaveSize);
            int lastInputInterleaveSize = inputSize - (inBlockCount - 1) * interleaveSize;
            int lastOutputInterleaveSize = outputSize - (outBlockCount - 1) * interleaveSize;
            int blocksToCopy = Math.Min(inBlockCount, outBlockCount);

            for (int b = 0; b < blocksToCopy; b++)
            {
                int currentInputInterleaveSize = b == inBlockCount - 1 ? lastInputInterleaveSize : interleaveSize;
                int currentOutputInterleaveSize = b == outBlockCount - 1 ? lastOutputInterleaveSize : interleaveSize;
                int bytesToCopy = Math.Min(currentInputInterleaveSize, currentOutputInterleaveSize);

                for (int i = 0; i < inputCount; i++)
                {
                    output.Write(inputs[i], interleaveSize * b, bytesToCopy);
                    if (bytesToCopy < currentOutputInterleaveSize)
                    {
                        output.Position += currentOutputInterleaveSize - bytesToCopy;
                    }
                }
            }

            //Simply setting the position past the end of the stream doesn't expand the stream,
            //so we do that manually if necessary
            output.SetLength(Math.Max(outputSize * inputCount, output.Length));
        }

        public static T[][] DeInterleave<T>(this T[] input, int interleaveSize, int outputCount, int outputSize = -1)
        {
            if (input.Length % outputCount != 0)
                throw new ArgumentOutOfRangeException(nameof(outputCount), outputCount,
                    $"The input array length ({input.Length}) must be divisible by the number of outputs.");

            int inputSize = input.Length / outputCount;
            if (outputSize == -1)
                outputSize = inputSize;

            int inBlockCount = inputSize.DivideByRoundUp(interleaveSize);
            int outBlockCount = outputSize.DivideByRoundUp(interleaveSize);
            int lastInputInterleaveSize = inputSize - (inBlockCount - 1) * interleaveSize;
            int lastOutputInterleaveSize = outputSize - (outBlockCount - 1) * interleaveSize;
            int blocksToCopy = Math.Min(inBlockCount, outBlockCount);

            var outputs = new T[outputCount][];
            for (int i = 0; i < outputCount; i++)
            {
                outputs[i] = new T[outputSize];
            }

            for (int b = 0; b < blocksToCopy; b++)
            {
                int currentInputInterleaveSize = b == inBlockCount - 1 ? lastInputInterleaveSize : interleaveSize;
                int currentOutputInterleaveSize = b == outBlockCount - 1 ? lastOutputInterleaveSize : interleaveSize;
                int bytesToCopy = Math.Min(currentInputInterleaveSize, currentOutputInterleaveSize);

                for (int o = 0; o < outputCount; o++)
                {
                    Array.Copy(input, interleaveSize * b * outputCount + currentInputInterleaveSize * o, outputs[o],
                        interleaveSize * b, bytesToCopy);
                }
            }

            return outputs;
        }

        public static byte[][] DeInterleave(this Stream input, int length, int interleaveSize, int outputCount, int outputSize = -1)
        {
            if (input.CanSeek)
            {
                long remainingLength = input.Length - input.Position;
                if (remainingLength < length)
                {
                    throw new ArgumentOutOfRangeException(nameof(length), length,
                        "Specified length is greater than the number of bytes remaining in the Stream");
                }
            }

            if (length % outputCount != 0)
                throw new ArgumentOutOfRangeException(nameof(outputCount), outputCount,
                    $"The input length ({length}) must be divisible by the number of outputs.");

            int inputSize = length / outputCount;
            if (outputSize == -1)
                outputSize = inputSize;

            int inBlockCount = inputSize.DivideByRoundUp(interleaveSize);
            int outBlockCount = outputSize.DivideByRoundUp(interleaveSize);
            int lastInputInterleaveSize = inputSize - (inBlockCount - 1) * interleaveSize;
            int lastOutputInterleaveSize = outputSize - (outBlockCount - 1) * interleaveSize;
            int blocksToCopy = Math.Min(inBlockCount, outBlockCount);

            var outputs = new byte[outputCount][];
            for (int i = 0; i < outputCount; i++)
            {
                outputs[i] = new byte[outputSize];
            }

            for (int b = 0; b < blocksToCopy; b++)
            {
                int currentInputInterleaveSize = b == inBlockCount - 1 ? lastInputInterleaveSize : interleaveSize;
                int currentOutputInterleaveSize = b == outBlockCount - 1 ? lastOutputInterleaveSize : interleaveSize;
                int bytesToCopy = Math.Min(currentInputInterleaveSize, currentOutputInterleaveSize);

                for (int o = 0; o < outputCount; o++)
                {
                    input.Read(outputs[o], interleaveSize * b, bytesToCopy);
                    if (bytesToCopy < currentInputInterleaveSize)
                    {
                        input.Position += currentInputInterleaveSize - bytesToCopy;
                    }
                }
            }

            return outputs;
        }

        public static byte[] ShortToInterleavedByte(this short[][] input)
        {
            int inputCount = input.Length;
            int length = input[0].Length;
            var output = new byte[inputCount * length * 2];

            for (int i = 0; i < length; i++)
            {
                for (int j = 0; j < inputCount; j++)
                {
                    int offset = (i * inputCount + j) * 2;
                    output[offset] = (byte)input[j][i];
                    output[offset + 1] = (byte)(input[j][i] >> 8);
                }
            }

            return output;
        }

        public static short[][] InterleavedByteToShort(this byte[] input, int outputCount)
        {
            int itemCount = input.Length / 2 / outputCount;
            var output = new short[outputCount][];
            for (int i = 0; i < outputCount; i++)
            {
                output[i] = new short[itemCount];
            }

            for (int i = 0; i < itemCount; i++)
            {
                for (int o = 0; o < outputCount; o++)
                {
                    int offset = (i * outputCount + o) * 2;
                    output[o][i] = (short)(input[offset] | (input[offset + 1] << 8));
                }
            }

            return output;
        }
    }
}

// ===== Utilities/Mdct.cs =====
namespace VGAudio.Utilities
{
    using System;
    using System.Collections.Generic;
    public class Mdct
    {
        public int MdctBits { get; }
        public int MdctSize { get; }
        public double Scale { get; }

        private static readonly object TableLock = new object();
        private static int _tableBits = -1;
        private static readonly List<double[]> SinTables = new List<double[]>();
        private static readonly List<double[]> CosTables = new List<double[]>();
        private static readonly List<int[]> ShuffleTables = new List<int[]>();

        private readonly double[] _mdctPrevious;
        private readonly double[] _imdctPrevious;
        private readonly double[] _imdctWindow;

        private readonly double[] _scratchMdct;
        private readonly double[] _scratchDct;

        public Mdct(int mdctBits, double[] window, double scale = 1)
        {
            SetTables(mdctBits);

            MdctBits = mdctBits;
            MdctSize = 1 << mdctBits;
            Scale = scale;

            if (window.Length < MdctSize)
            {
                throw new ArgumentException("Window must be as long as the MDCT size.", nameof(window));
            }

            _mdctPrevious = new double[MdctSize];
            _imdctPrevious = new double[MdctSize];
            _scratchMdct = new double[MdctSize];
            _scratchDct = new double[MdctSize];
            _imdctWindow = window;
        }

        private static void SetTables(int maxBits)
        {
            lock (TableLock)
            {
                if (maxBits > _tableBits)
                {
                    for (int i = _tableBits + 1; i <= maxBits; i++)
                    {
                        GenerateTrigTables(i, out double[] sin, out double[] cos);
                        SinTables.Add(sin);
                        CosTables.Add(cos);
                        ShuffleTables.Add(GenerateShuffleTable(i));
                    }
                    _tableBits = maxBits;
                }
            }
        }

        public void RunMdct(double[] input, double[] output)
        {
            if (input.Length < MdctSize)
            {
                throw new ArgumentException("Input must be as long as the MDCT size.", nameof(input));
            }

            if (output.Length < MdctSize)
            {
                throw new ArgumentException("Output must be as long as the MDCT size.", nameof(output));
            }

            int size = MdctSize;
            int half = size / 2;
            double[] dctIn = _scratchMdct;

            for (int i = 0; i < half; i++)
            {
                double a = _imdctWindow[half - i - 1] * -input[half + i];
                double b = _imdctWindow[half + i] * input[half - i - 1];
                double c = _imdctWindow[i] * _mdctPrevious[i];
                double d = _imdctWindow[size - i - 1] * _mdctPrevious[size - i - 1];

                dctIn[i] = a - b;
                dctIn[half + i] = c - d;
            }

            Dct4(dctIn, output);
            Array.Copy(input, _mdctPrevious, input.Length);
        }

        public void RunImdct(double[] input, double[] output)
        {
            if (input.Length < MdctSize)
            {
                throw new ArgumentException("Input must be as long as the MDCT size.", nameof(input));
            }

            if (output.Length < MdctSize)
            {
                throw new ArgumentException("Output must be as long as the MDCT size.", nameof(output));
            }

            int size = MdctSize;
            int half = size / 2;
            double[] dctOut = _scratchMdct;

            Dct4(input, dctOut);

            for (int i = 0; i < half; i++)
            {
                output[i] = _imdctWindow[i] * dctOut[i + half] + _imdctPrevious[i];
                output[i + half] = _imdctWindow[i + half] * -dctOut[size - 1 - i] - _imdctPrevious[i + half];
                _imdctPrevious[i] = _imdctWindow[size - 1 - i] * -dctOut[half - i - 1];
                _imdctPrevious[i + half] = _imdctWindow[half - i - 1] * dctOut[i];
            }
        }

        /// <summary>
        /// Does a Type-4 DCT.
        /// </summary>
        /// <param name="input">The input array containing the time or frequency-domain samples</param>
        /// <param name="output">The output array that will contain the transformed time or frequency-domain samples</param>
        private void Dct4(double[] input, double[] output)
        {
            int[] shuffleTable = ShuffleTables[MdctBits];
            double[] sinTable = SinTables[MdctBits];
            double[] cosTable = CosTables[MdctBits];
            double[] dctTemp = _scratchDct;

            int size = MdctSize;
            int lastIndex = size - 1;
            int halfSize = size / 2;

            for (int i = 0; i < halfSize; i++)
            {
                int i2 = i * 2;
                double a = input[i2];
                double b = input[lastIndex - i2];
                double sin = sinTable[i];
                double cos = cosTable[i];
                dctTemp[i2] = a * cos + b * sin;
                dctTemp[i2 + 1] = a * sin - b * cos;
            }
            int stageCount = MdctBits - 1;

            for (int stage = 0; stage < stageCount; stage++)
            {
                int blockCount = 1 << stage;
                int blockSizeBits = stageCount - stage;
                int blockHalfSizeBits = blockSizeBits - 1;
                int blockSize = 1 << blockSizeBits;
                int blockHalfSize = 1 << blockHalfSizeBits;
                sinTable = SinTables[blockHalfSizeBits];
                cosTable = CosTables[blockHalfSizeBits];

                for (int block = 0; block < blockCount; block++)
                {
                    for (int i = 0; i < blockHalfSize; i++)
                    {
                        int frontPos = (block * blockSize + i) * 2;
                        int backPos = frontPos + blockSize;
                        double a = dctTemp[frontPos] - dctTemp[backPos];
                        double b = dctTemp[frontPos + 1] - dctTemp[backPos + 1];
                        double sin = sinTable[i];
                        double cos = cosTable[i];
                        dctTemp[frontPos] += dctTemp[backPos];
                        dctTemp[frontPos + 1] += dctTemp[backPos + 1];
                        dctTemp[backPos] = a * cos + b * sin;
                        dctTemp[backPos + 1] = a * sin - b * cos;
                    }
                }
            }

            for (int i = 0; i < MdctSize; i++)
            {
                output[i] = dctTemp[shuffleTable[i]] * Scale;
            }
        }

        internal static void GenerateTrigTables(int sizeBits, out double[] sin, out double[] cos)
        {
            int size = 1 << sizeBits;
            sin = new double[size];
            cos = new double[size];

            for (int i = 0; i < size; i++)
            {
                double value = Math.PI * (4 * i + 1) / (4 * size);
                sin[i] = Math.Sin(value);
                cos[i] = Math.Cos(value);
            }
        }

        internal static int[] GenerateShuffleTable(int sizeBits)
        {
            int size = 1 << sizeBits;
            var table = new int[size];

            for (int i = 0; i < size; i++)
            {
                table[i] = Bit.BitReverse32(i ^ (i / 2), sizeBits);
            }

            return table;
        }

        // ReSharper disable once UnusedMember.Local
        /// <summary>
        /// Does a Type-4 DCT. Intended for reference.
        /// </summary>
        /// <param name="input">The input array containing the time or frequency-domain samples</param>
        /// <param name="output">The output array that will contain the transformed time or frequency-domain samples</param>
        private void Dct4Slow(double[] input, double[] output)
        {
            for (int k = 0; k < MdctSize; k++)
            {
                double sample = 0;
                for (int n = 0; n < MdctSize; n++)
                {
                    double angle = Math.PI / MdctSize * (k + 0.5) * (n + 0.5);
                    sample += Math.Cos(angle) * input[n];
                }
                output[k] = sample * Scale;
            }
        }
    }
}

// ===== Utilities/Parallel.cs =====
namespace VGAudio.Utilities
{
    using System;
    public static class Parallel
    {
        private static bool RunInParallel = true;

        public static void For(int fromInclusive, int toExclusive, Action<int> body)
        {
            if (RunInParallel)
            {
                System.Threading.Tasks.Parallel.For(fromInclusive, toExclusive, body);
                return;
            }

            for (int i = fromInclusive; i < toExclusive; i++)
            {
                body(i);
            }
        }
    }
}

// ===== Utilities/Riff/MediaSubtypes.cs =====
namespace VGAudio.Utilities.Riff
{
    using System;
    public static class MediaSubtypes
    {
        public static Guid MediaSubtypePcm { get; } = new Guid("00000001-0000-0010-8000-00AA00389B71");
        public static Guid MediaSubtypeAtrac9 { get; } = new Guid("47E142D2-36BA-4d8d-88FC-61654F8C836C");
    }
}

// ===== Utilities/Riff/RiffChunk.cs =====
namespace VGAudio.Utilities.Riff
{
    using System.IO;
    public class RiffChunk
    {
        public string ChunkId { get; set; }
        public int Size { get; set; }
        public string Type { get; set; }

        public static RiffChunk Parse(BinaryReader reader)
        {
            var chunk = new RiffChunk
            {
                ChunkId = reader.ReadUTF8(4),
                Size = reader.ReadInt32(),
                Type = reader.ReadUTF8(4)
            };

            if (chunk.ChunkId != "RIFF")
            {
                throw new InvalidDataException("Not a valid RIFF file");
            }

            return chunk;
        }
    }
}

// ===== Utilities/Riff/RiffParser.cs =====
namespace VGAudio.Utilities.Riff
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using static VGAudio.Utilities.Helpers;
    public class RiffParser
    {
        public RiffChunk RiffChunk { get; set; }
        public bool ReadDataChunk { get; set; } = true;
        private Dictionary<string, RiffSubChunk> SubChunks { get; } = new Dictionary<string, RiffSubChunk>();

        private Dictionary<string, Func<RiffParser, BinaryReader, RiffSubChunk>> RegisteredSubChunks { get; } =
            new Dictionary<string, Func<RiffParser, BinaryReader, RiffSubChunk>>
            {
                ["fmt "] = WaveFmtChunk.Parse,
                ["smpl"] = WaveSmplChunk.Parse,
                ["fact"] = WaveFactChunk.Parse,
                ["data"] = WaveDataChunk.Parse
            };

        public Func<RiffParser, BinaryReader, WaveFormatExtensible> FormatExtensibleParser { get; set; } = WaveFormatExtensible.Parse;

        public void RegisterSubChunk(string id, Func<RiffParser, BinaryReader, RiffSubChunk> subChunkReader)
        {
            if (id.Length != 4)
            {
                throw new NotSupportedException("Subchunk ID must be 4 characters long");
            }

            RegisteredSubChunks[id] = subChunkReader;
        }

        public void ParseRiff(Stream file)
        {
            using (BinaryReader reader = GetBinaryReader(file, Endianness.LittleEndian))
            {
                RiffChunk = RiffChunk.Parse(reader);
                SubChunks.Clear();

                // Size is counted from after the ChunkSize field, not the RiffType field
                long startOffset = reader.BaseStream.Position - 4;
                long endOffset = startOffset + RiffChunk.Size;

                // Make sure 8 bytes are available for the subchunk header
                while (reader.BaseStream.Position + 8 < endOffset)
                {
                    RiffSubChunk subChunk = ParseSubChunk(reader);
                    SubChunks[subChunk.SubChunkId] = subChunk;
                }
            }
        }

        public List<RiffSubChunk> GetAllSubChunks() => SubChunks.Values.ToList();

        public T GetSubChunk<T>(string id) where T : RiffSubChunk
        {
            SubChunks.TryGetValue(id, out RiffSubChunk chunk);
            return chunk as T;
        }

        private RiffSubChunk ParseSubChunk(BinaryReader reader)
        {
            string id = reader.ReadUTF8(4);
            reader.BaseStream.Position -= 4;
            long startOffset = reader.BaseStream.Position + 8;

            RiffSubChunk subChunk = RegisteredSubChunks.TryGetValue(id, out Func<RiffParser, BinaryReader, RiffSubChunk> parser) ? parser(this, reader) : new RiffSubChunk(reader);

            long endOffset = startOffset + subChunk.SubChunkSize;
            int remainingBytes = (int)Math.Max(endOffset - reader.BaseStream.Position, 0);
            subChunk.Extra = reader.ReadBytes(remainingBytes);

            reader.BaseStream.Position = endOffset + (endOffset & 1); // Subchunks are 2-byte aligned
            return subChunk;
        }
    }
}

// ===== Utilities/Riff/RiffSubchunk.cs =====
namespace VGAudio.Utilities.Riff
{
    using System.IO;
    public class RiffSubChunk
    {
        public string SubChunkId { get; set; }
        public int SubChunkSize { get; set; }
        public byte[] Extra { get; set; }

        public RiffSubChunk(BinaryReader reader)
        {
            SubChunkId = reader.ReadUTF8(4);
            SubChunkSize = reader.ReadInt32();
        }
    }
}

// ===== Utilities/Riff/WaveDataChunk.cs =====
namespace VGAudio.Utilities.Riff
{
    using System.IO;
    public class WaveDataChunk : RiffSubChunk
    {
        public byte[] Data { get; set; }

        protected WaveDataChunk(RiffParser parser, BinaryReader reader) : base(reader)
        {
            if (parser.ReadDataChunk)
            {
                Data = reader.ReadBytes(SubChunkSize);
            }
        }

        public static WaveDataChunk Parse(RiffParser parser, BinaryReader reader) => new WaveDataChunk(parser, reader);
    }
}

// ===== Utilities/Riff/WaveFactChunk.cs =====
namespace VGAudio.Utilities.Riff
{
    using System.IO;
    public class WaveFactChunk : RiffSubChunk
    {
        public int SampleCount { get; set; }

        protected WaveFactChunk(BinaryReader reader) : base(reader)
        {
            SampleCount = reader.ReadInt32();
        }

        public static WaveFactChunk Parse(RiffParser parser, BinaryReader reader) => new WaveFactChunk(reader);
    }
}

// ===== Utilities/Riff/WaveFmtChunk.cs =====
namespace VGAudio.Utilities.Riff
{
    using System;
    using System.IO;
    public class WaveFmtChunk : RiffSubChunk
    {
        public int FormatTag { get; set; }
        public int ChannelCount { get; set; }
        public int SampleRate { get; set; }
        public int AvgBytesPerSec { get; set; }
        public int BlockAlign { get; set; }
        public int BitsPerSample { get; set; }
        public WaveFormatExtensible Ext { get; set; }

        protected WaveFmtChunk(RiffParser parser, BinaryReader reader) : base(reader)
        {
            FormatTag = reader.ReadUInt16();
            ChannelCount = reader.ReadInt16();
            SampleRate = reader.ReadInt32();
            AvgBytesPerSec = reader.ReadInt32();
            BlockAlign = reader.ReadInt16();
            BitsPerSample = reader.ReadInt16();

            if (FormatTag == WaveFormatTags.WaveFormatExtensible && parser.FormatExtensibleParser != null)
            {
                long startOffset = reader.BaseStream.Position + 2;
                Ext = parser.FormatExtensibleParser(parser, reader);

                long endOffset = startOffset + Ext.Size;
                int remainingBytes = (int)Math.Max(endOffset - reader.BaseStream.Position, 0);
                Ext.Extra = reader.ReadBytes(remainingBytes);
            }
        }

        public static WaveFmtChunk Parse(RiffParser parser, BinaryReader reader) => new WaveFmtChunk(parser, reader);
    }
}

// ===== Utilities/Riff/WaveFormatExtensible.cs =====
namespace VGAudio.Utilities.Riff
{
    using System;
    using System.IO;
    public class WaveFormatExtensible
    {
        public int Size { get; set; }
        public int ValidBitsPerSample { get; set; }
        public int SamplesPerBlock
        {
            get => ValidBitsPerSample;
            set => ValidBitsPerSample = value;
        }
        public uint ChannelMask { get; set; }
        public Guid SubFormat { get; set; }
        public byte[] Extra { get; set; }

        protected WaveFormatExtensible(BinaryReader reader)
        {
            Size = reader.ReadInt16();

            ValidBitsPerSample = reader.ReadInt16();
            ChannelMask = reader.ReadUInt32();
            SubFormat = new Guid(reader.ReadBytes(16));
        }

        public static WaveFormatExtensible Parse(RiffParser parser, BinaryReader reader) =>
            new WaveFormatExtensible(reader);
    }
}

// ===== Utilities/Riff/WaveFormatTags.cs =====
namespace VGAudio.Utilities.Riff
{
    public static class WaveFormatTags
    {
        public static int WaveFormatPcm { get; } = 0x0001;
        public static int WaveFormatExtensible { get; } = 0xFFFE;
    }
}

// ===== Utilities/Riff/WaveSmplChunk.cs =====
namespace VGAudio.Utilities.Riff
{
    using System.IO;
    public class WaveSmplChunk : RiffSubChunk
    {
        public int Manufacturer { get; set; }
        public int Product { get; set; }
        public int SamplePeriod { get; set; }
        public int MidiUnityNote { get; set; }
        public int MidiPitchFraction { get; set; }
        public int SmpteFormat { get; set; }
        public int SmpteOffset { get; set; }
        public int SampleLoops { get; set; }
        public int SamplerData { get; set; }
        public SampleLoop[] Loops { get; set; }

        protected WaveSmplChunk(BinaryReader reader) : base(reader)
        {
            Manufacturer = reader.ReadInt32();
            Product = reader.ReadInt32();
            SamplePeriod = reader.ReadInt32();
            MidiUnityNote = reader.ReadInt32();
            MidiPitchFraction = reader.ReadInt32();
            SmpteFormat = reader.ReadInt32();
            SmpteOffset = reader.ReadInt32();
            SampleLoops = reader.ReadInt32();
            SamplerData = reader.ReadInt32();
            Loops = new SampleLoop[SampleLoops];

            for(int i = 0; i < SampleLoops; i++)
            {
                Loops[i] = new SampleLoop
                {
                    CuePointId = reader.ReadInt32(),
                    Type = reader.ReadInt32(),
                    Start = reader.ReadInt32(),
                    End = reader.ReadInt32(),
                    Fraction = reader.ReadInt32(),
                    PlayCount = reader.ReadInt32()
                };
            }
        }

        public static WaveSmplChunk Parse(RiffParser parser, BinaryReader reader) => new WaveSmplChunk(reader);
    }

    public class SampleLoop
    {
        public int CuePointId { get; set; }
        public int Type { get; set; }
        public int Start { get; set; }
        public int End { get; set; }
        public int Fraction { get; set; }
        public int PlayCount { get; set; }
    }
}
