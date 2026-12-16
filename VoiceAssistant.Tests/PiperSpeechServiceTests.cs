using VoiceAssistant.Services;
using Xunit;

namespace VoiceAssistant.Tests;

public sealed class PiperSpeechServiceTests
{
    [Fact]
    public void GetInstalledVoices_OnlyReturnsModelsWithMatchingConfigFiles()
    {
        var directory = CreateTestDirectory();
        try
        {
            var completeModel = Path.Combine(directory, "en_US-lessac-medium.onnx");
            File.WriteAllBytes(completeModel, []);
            File.WriteAllText(completeModel + ".json", "{}");
            File.WriteAllBytes(Path.Combine(directory, "de_DE-thorsten-medium.onnx"), []);
            File.WriteAllText(Path.Combine(directory, "orphan.onnx.json"), "{}");
            var service = new PiperSpeechService(directory, Path.Combine(directory, "piper.exe"),
                Path.Combine(directory, "bundled"));

            var voice = Assert.Single(service.GetInstalledVoices());

            Assert.Equal("en_US-lessac-medium", voice.Name);
            Assert.Equal(completeModel, voice.ModelPath);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task SpeakAsync_WhenPiperRuntimeIsMissing_ReportsSetupGuidance()
    {
        var directory = CreateTestDirectory();
        try
        {
            var modelPath = Path.Combine(directory, "en_US-lessac-medium.onnx");
            File.WriteAllBytes(modelPath, []);
            File.WriteAllText(modelPath + ".json", "{}");
            var service = new PiperSpeechService(directory, Path.Combine(directory, "missing-piper.exe"),
                Path.Combine(directory, "bundled"));
            var voice = Assert.Single(service.GetInstalledVoices());

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SpeakAsync("Hello", voice, CancellationToken.None));

            Assert.Contains("Install piper-tts", exception.Message);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void GetInstalledVoices_IncludesBundledVoicesAndPrefersLocalDuplicates()
    {
        var directory = CreateTestDirectory();
        try
        {
            var bundledDirectory = Path.Combine(directory, "bundled");
            Directory.CreateDirectory(bundledDirectory);
            var bundledJoePath = Path.Combine(bundledDirectory, "en_US-joe-medium.onnx");
            File.WriteAllBytes(bundledJoePath, []);
            File.WriteAllText(bundledJoePath + ".json", "{}");
            var kathleenPath = Path.Combine(bundledDirectory, "en_US-kathleen-medium.onnx");
            File.WriteAllBytes(kathleenPath, []);
            File.WriteAllText(kathleenPath + ".json", "{}");

            var localJoePath = Path.Combine(directory, "en_US-joe-medium.onnx");
            File.WriteAllBytes(localJoePath, []);
            File.WriteAllText(localJoePath + ".json", "{}");
            var service = new PiperSpeechService(directory, Path.Combine(directory, "piper.exe"), bundledDirectory);

            var voices = service.GetInstalledVoices();

            Assert.Equal(PiperSpeechService.DefaultVoiceName, voices[0].Name);
            Assert.Equal(localJoePath, voices[0].ModelPath);
            Assert.Contains(voices, voice => voice.Name == "en_US-kathleen-medium" && voice.ModelPath == kathleenPath);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string CreateTestDirectory()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "PiperSpeechServiceTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}