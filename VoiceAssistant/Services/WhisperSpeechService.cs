using System.IO;
using System.Text;
using NAudio.Wave;
using Whisper.net;
using Whisper.net.Ggml;

namespace VoiceAssistant.Services;

public sealed class WhisperSpeechService
{
    private readonly SemaphoreSlim _modelDownloadLock = new(1, 1);

    public WhisperSpeechService()
    {
        ModelPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VoiceAssistant",
            "Models",
            "ggml-base.en.bin");
    }

    public string ModelPath { get; }

    public bool IsModelAvailable => File.Exists(ModelPath);

    public async Task DownloadModelAsync(CancellationToken cancellationToken = default)
    {
        await _modelDownloadLock.WaitAsync(cancellationToken);
        try
        {
            if (IsModelAvailable)
            {
                return;
            }

            var modelDirectory = Path.GetDirectoryName(ModelPath)!;
            Directory.CreateDirectory(modelDirectory);
            var temporaryPath = Path.Combine(modelDirectory, $"{Guid.NewGuid():N}.download");
            try
            {
                using var modelStream = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.BaseEn);
                await using (var modelFile = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await modelStream.CopyToAsync(modelFile, cancellationToken);
                    await modelFile.FlushAsync(cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, ModelPath, true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        finally
        {
            _modelDownloadLock.Release();
        }
    }

    public async Task<string> TranscribeAsync(byte[] waveAudio, CancellationToken cancellationToken = default)
    {
        if (!ContainsSpeech(waveAudio))
        {
            throw new InvalidOperationException("No speech was detected in the recording. Please try again.");
        }

        if (!IsModelAvailable)
        {
            throw new InvalidOperationException(
                "The Whisper base.en model is unavailable. Restart the app while connected to the internet to download it.");
        }

        using var whisperFactory = WhisperFactory.FromPath(ModelPath);
        using var processor = whisperFactory.CreateBuilder()
            .WithLanguage("en")
            .Build();
        using var audio = new MemoryStream(waveAudio, false);
        var recognizedText = new StringBuilder();
        await foreach (var segment in processor.ProcessAsync(audio))
        {
            cancellationToken.ThrowIfCancellationRequested();
            recognizedText.Append(segment.Text);
        }

        var result = recognizedText.ToString().Trim();
        if (result.Length == 0)
        {
            throw new InvalidOperationException("I couldn't recognize any speech. Check your microphone and try again.");
        }

        return result;
    }

    private static bool ContainsSpeech(byte[] waveAudio)
    {
        using var waveStream = new MemoryStream(waveAudio, false);
        using var reader = new WaveFileReader(waveStream);
        if (reader.WaveFormat.Encoding != WaveFormatEncoding.Pcm || reader.WaveFormat.BitsPerSample != 16)
        {
            throw new InvalidOperationException("The recording audio format isn't supported.");
        }

        var pcmAudio = new byte[checked((int)reader.Length)];
        var bytesRead = 0;
        while (bytesRead < pcmAudio.Length)
        {
            var read = reader.Read(pcmAudio, bytesRead, pcmAudio.Length - bytesRead);
            if (read == 0)
            {
                break;
            }

            bytesRead += read;
        }

        return PcmAudioLevelCalculator.HasSpeech(
            pcmAudio.AsSpan(0, bytesRead), reader.WaveFormat.Channels, 1);
    }
}