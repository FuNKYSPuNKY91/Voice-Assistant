using VoiceAssistant.Services;
using Xunit;

namespace VoiceAssistant.Tests;

public sealed class PcmChannelExtractorTests
{
    [Fact]
    public void ExtractChannel_SelectsFirstStereoChannel()
    {
        byte[] stereoAudio = [1, 0, 17, 0, 2, 0, 34, 0];

        var result = PcmChannelExtractor.ExtractChannel([stereoAudio], 2, 1);

        Assert.Equal(new byte[] { 1, 0, 2, 0 }, result);
    }

    [Fact]
    public void ExtractChannel_SelectsSecondStereoChannel()
    {
        byte[] stereoAudio = [1, 0, 17, 0, 2, 0, 34, 0];

        var result = PcmChannelExtractor.ExtractChannel([stereoAudio], 2, 2);

        Assert.Equal(new byte[] { 17, 0, 34, 0 }, result);
    }

    [Fact]
    public void ExtractChannel_PreservesMonoInput()
    {
        byte[] monoAudio = [1, 0, 2, 0];

        var result = PcmChannelExtractor.ExtractChannel([monoAudio], 1, 1);

        Assert.Equal(monoAudio, result);
    }

    [Fact]
    public void ExtractChannel_PreservesFrameAlignmentAcrossFragmentedBuffers()
    {
        byte[][] fragments = [[1], [0, 17], [0, 2, 0], [34, 0]];

        var result = PcmChannelExtractor.ExtractChannel(fragments, 2, 2);

        Assert.Equal(new byte[] { 17, 0, 34, 0 }, result);
    }

    [Fact]
    public void CalculateRmsPercent_UsesTheSelectedChannel()
    {
        byte[] stereoAudio = [0, 64, 0, 0, 0, 64, 0, 0];

        var firstChannelLevel = PcmAudioLevelCalculator.CalculateRmsPercent(stereoAudio, 2, 1);
        var secondChannelLevel = PcmAudioLevelCalculator.CalculateRmsPercent(stereoAudio, 2, 2);

        Assert.InRange(firstChannelLevel, 49.9f, 50.1f);
        Assert.Equal(0, secondChannelLevel);
    }

    [Fact]
    public void CalculateRmsPercent_ReturnsZeroForSilence()
    {
        var level = PcmAudioLevelCalculator.CalculateRmsPercent(new byte[8], 2, 1);

        Assert.Equal(0, level);
    }
}