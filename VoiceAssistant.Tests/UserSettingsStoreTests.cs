using VoiceAssistant.Models;
using VoiceAssistant.Services;
using Xunit;

namespace VoiceAssistant.Tests;

public sealed class UserSettingsStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsPreferences()
    {
        var directory = CreateTestDirectory();
        try
        {
            var store = new UserSettingsStore(Path.Combine(directory, "settings.json"));
            var expected = new UserSettings
            {
                IsDarkMode = false,
                MicrophoneDeviceNumber = 2,
                MicrophoneName = "Focusrite USB Audio",
                MicrophoneChannelCount = 2,
                MicrophoneChannelNumber = 2,
                OllamaModel = "qwen3:8b",
                SpeechVoice = "Microsoft David Desktop",
                SpeechEngine = PiperSpeechService.EngineName,
                PiperVoice = "en_US-lessac-medium"
            };

            store.Save(expected);

            var actual = store.Load();
            Assert.Equal(expected.IsDarkMode, actual.IsDarkMode);
            Assert.Equal(expected.MicrophoneDeviceNumber, actual.MicrophoneDeviceNumber);
            Assert.Equal(expected.MicrophoneName, actual.MicrophoneName);
            Assert.Equal(expected.MicrophoneChannelCount, actual.MicrophoneChannelCount);
            Assert.Equal(expected.MicrophoneChannelNumber, actual.MicrophoneChannelNumber);
            Assert.Equal(expected.OllamaModel, actual.OllamaModel);
            Assert.Equal(expected.SpeechVoice, actual.SpeechVoice);
            Assert.Equal(expected.SpeechEngine, actual.SpeechEngine);
            Assert.Equal(expected.PiperVoice, actual.PiperVoice);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Load_WhenSettingsFileIsMissingOrInvalid_ReturnsDefaults()
    {
        var directory = CreateTestDirectory();
        try
        {
            var settingsPath = Path.Combine(directory, "settings.json");
            var store = new UserSettingsStore(settingsPath);

            Assert.True(store.Load().IsDarkMode);

            File.WriteAllText(settingsPath, "not valid JSON");

            Assert.True(store.Load().IsDarkMode);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string CreateTestDirectory()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "UserSettingsStoreTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}