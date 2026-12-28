namespace VoiceAssistant.Models;

public sealed class UserSettings
{
    public const string DefaultModelProvider = "Ollama";
    public const string DefaultWakeWord = "Hey Moscovium";
    public const double DefaultWakeWordSensitivity = 0.15;
    public const double DefaultStopCommandSensitivity = 0.25;
    public const int DefaultGpuOffloadLayers = -1;

    public bool IsDarkMode { get; set; } = true;

    public int? MicrophoneDeviceNumber { get; set; }

    public string? MicrophoneName { get; set; }

    public int? MicrophoneChannelCount { get; set; }

    public int? MicrophoneChannelNumber { get; set; }

    public string ModelProvider { get; set; } = DefaultModelProvider;

    public string? OllamaModel { get; set; }

    public string? LmStudioModel { get; set; }

    public int GpuOffloadLayers { get; set; } = DefaultGpuOffloadLayers;

    public string? SpeechVoice { get; set; }

    public string? SpeechEngine { get; set; }

    public string? PiperVoice { get; set; }

    public string? VoiceStudioVoiceId { get; set; }

    public string? Agent { get; set; }

    public string? WorkspaceDirectory { get; set; }

    public bool WorkspaceModeEnabled { get; set; } = true;

    public string WakeWord { get; set; } = DefaultWakeWord;

    public double WakeWordSensitivity { get; set; } = DefaultWakeWordSensitivity;

    public double StopCommandSensitivity { get; set; } = DefaultStopCommandSensitivity;
}