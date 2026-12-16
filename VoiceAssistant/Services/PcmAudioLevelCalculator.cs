using System.Buffers.Binary;

namespace VoiceAssistant.Services;

public static class PcmAudioLevelCalculator
{
    public static bool HasSpeech(ReadOnlySpan<byte> audio, int channelCount, int selectedChannelNumber) =>
        CalculateRmsPercent(audio, channelCount, selectedChannelNumber) >= VoiceActivityDetector.SpeechThresholdPercent;

    public static float CalculateRmsPercent(ReadOnlySpan<byte> audio, int channelCount, int selectedChannelNumber)
    {
        if (channelCount < 1 || selectedChannelNumber < 1 || selectedChannelNumber > channelCount)
        {
            throw new ArgumentOutOfRangeException(nameof(selectedChannelNumber), "The selected channel must be available.");
        }

        var frameSize = channelCount * sizeof(short);
        var channelOffset = (selectedChannelNumber - 1) * sizeof(short);
        var completeAudioLength = audio.Length - audio.Length % frameSize;
        double sumOfSquares = 0;
        var sampleCount = 0;

        for (var offset = channelOffset; offset + sizeof(short) <= completeAudioLength; offset += frameSize)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(audio.Slice(offset, sizeof(short)));
            sumOfSquares += (double)sample * sample;
            sampleCount++;
        }

        if (sampleCount == 0)
        {
            return 0;
        }

        return (float)(Math.Sqrt(sumOfSquares / sampleCount) / 32768 * 100);
    }
}