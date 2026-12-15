namespace VoiceAssistant.Models;

public sealed class UserSettings
{
    public bool IsDarkMode { get; set; } = true;

    public int? MicrophoneDeviceNumber { get; set; }

    public string? MicrophoneName { get; set; }

    public int? MicrophoneChannelCount { get; set; }

    public int? MicrophoneChannelNumber { get; set; }

    public string? OllamaModel { get; set; }

    public string? SpeechVoice { get; set; }

    public string? SpeechEngine { get; set; }

    public string? PiperVoice { get; set; }
}