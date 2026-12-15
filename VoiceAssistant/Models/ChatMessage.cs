namespace VoiceAssistant.Models;

public sealed record ChatMessage(string Role, string Content);

public sealed record MicrophoneDevice(int DeviceNumber, string Name, int ChannelCount)
{
    public override string ToString() => Name;
}

public sealed record MicrophoneChannel(int ChannelNumber)
{
    public override string ToString() => $"Input {ChannelNumber}";
}