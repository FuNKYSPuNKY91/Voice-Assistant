using System.IO;

namespace VoiceAssistant.Services;

public static class PcmChannelExtractor
{
    public static byte[] ExtractChannel(IEnumerable<byte[]> audioBuffers, int channelCount, int channelNumber)
    {
        ArgumentNullException.ThrowIfNull(audioBuffers);
        if (channelCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(channelCount), "The audio must contain at least one channel.");
        }

        if (channelNumber < 1 || channelNumber > channelCount)
        {
            throw new ArgumentOutOfRangeException(nameof(channelNumber), "The selected channel is not available.");
        }

        var frameSize = sizeof(short) * channelCount;
        var selectedChannelOffset = sizeof(short) * (channelNumber - 1);
        var pendingFrame = new byte[frameSize];
        var pendingByteCount = 0;
        using var output = new MemoryStream();

        foreach (var buffer in audioBuffers)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            var bufferOffset = 0;

            if (pendingByteCount > 0)
            {
                var bytesToCopy = Math.Min(frameSize - pendingByteCount, buffer.Length);
                Buffer.BlockCopy(buffer, 0, pendingFrame, pendingByteCount, bytesToCopy);
                pendingByteCount += bytesToCopy;
                bufferOffset = bytesToCopy;
                if (pendingByteCount == frameSize)
                {
                    output.Write(pendingFrame, selectedChannelOffset, sizeof(short));
                    pendingByteCount = 0;
                }
            }

            var remainingBytes = buffer.Length - bufferOffset;
            var completeFrameBytes = remainingBytes - remainingBytes % frameSize;
            for (var offset = bufferOffset; offset < bufferOffset + completeFrameBytes; offset += frameSize)
            {
                output.Write(buffer, offset + selectedChannelOffset, sizeof(short));
            }

            bufferOffset += completeFrameBytes;
            var trailingBytes = buffer.Length - bufferOffset;
            if (trailingBytes > 0)
            {
                Buffer.BlockCopy(buffer, bufferOffset, pendingFrame, 0, trailingBytes);
                pendingByteCount = trailingBytes;
            }
        }

        if (pendingByteCount > 0)
        {
            throw new InvalidDataException("The captured PCM audio ended in the middle of a sample frame.");
        }

        return output.ToArray();
    }
}