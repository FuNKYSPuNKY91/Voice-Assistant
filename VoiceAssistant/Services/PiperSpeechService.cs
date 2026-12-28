using System.Diagnostics;
using System.IO;
using NAudio.Wave;
using VoiceAssistant.Models;

namespace VoiceAssistant.Services;

public sealed class PiperSpeechService
{
    public const string EngineName = "Piper";
    public const string DefaultVoiceName = "en_US-joe-medium";

    private readonly string? _executablePath;
    private readonly bool _usesBundledPython;

    public PiperSpeechService(string? voicesDirectory = null, string? executablePath = null,
        string? bundledVoicesDirectory = null, string? bundledRuntimeDirectory = null)
    {
        VoicesDirectory = voicesDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VoiceAssistant",
            "Piper",
            "voices");
        BundledVoicesDirectory = bundledVoicesDirectory ?? Path.Combine(AppContext.BaseDirectory, "Piper", "voices");
        BundledRuntimeDirectory = bundledRuntimeDirectory ?? Path.Combine(AppContext.BaseDirectory, "Piper", "runtime");
        var bundledPythonPath = Path.Combine(BundledRuntimeDirectory, "python.exe");
        if (executablePath is not null)
        {
            _executablePath = executablePath;
        }
        else if (File.Exists(bundledPythonPath))
        {
            _executablePath = bundledPythonPath;
            _usesBundledPython = true;
        }
        else
        {
            _executablePath = FindExecutable(VoicesDirectory);
        }
    }

    public string VoicesDirectory { get; }

    public string BundledVoicesDirectory { get; }

    public string BundledRuntimeDirectory { get; }

    public string? RuntimeExecutablePath => _executablePath;

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_executablePath) && File.Exists(_executablePath);

    public IReadOnlyList<PiperVoiceModel> GetInstalledVoices()
    {
        return new[] { VoicesDirectory, BundledVoicesDirectory }
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.onnx", SearchOption.TopDirectoryOnly))
            .Where(modelPath => File.Exists(modelPath + ".json"))
            .Select(modelPath => new PiperVoiceModel(Path.GetFileNameWithoutExtension(modelPath), modelPath))
            .GroupBy(voice => voice.Name, StringComparer.OrdinalIgnoreCase)
            .Select(voices => voices.First())
            .OrderBy(voice => voice.Name.Equals(DefaultVoiceName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(voice => voice.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task SpeakAsync(string text, PiperVoiceModel voice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(voice);
        cancellationToken.ThrowIfCancellationRequested();
        text = SpeechTextFormatter.FormatForSpeech(text);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (!IsAvailable)
        {
            throw new InvalidOperationException(
                "The bundled Piper runtime is missing. Rebuild or publish the app to include it, or install piper-tts and make piper.exe available on PATH.");
        }

        if (!File.Exists(voice.ModelPath) || !File.Exists(voice.ModelPath + ".json"))
        {
            throw new FileNotFoundException("The selected Piper voice model or its .onnx.json config file is missing.",
                voice.ModelPath);
        }

        var outputPath = Path.Combine(Path.GetTempPath(), $"VoiceAssistant-{Guid.NewGuid():N}.wav");
        try
        {
            await SynthesizeAsync(text, voice.ModelPath, outputPath, cancellationToken);
            await PlayAudioAsync(outputPath, cancellationToken);
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    private async Task SynthesizeAsync(string text, string modelPath, string outputPath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath!,
            WorkingDirectory = Path.GetDirectoryName(_executablePath!) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (_usesBundledPython)
        {
            startInfo.ArgumentList.Add("-m");
            startInfo.ArgumentList.Add("piper_tts");
        }

        startInfo.ArgumentList.Add("--model");
        startInfo.ArgumentList.Add(modelPath);
        startInfo.ArgumentList.Add("--output_file");
        startInfo.ArgumentList.Add(outputPath);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("Piper could not be started.");
        }

        using var cancellationRegistration = cancellationToken.Register(() => TryKill(process));
        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteLineAsync(text.ReplaceLineEndings(" "));
        process.StandardInput.Close();
        await process.WaitForExitAsync(cancellationToken);
        var standardOutput = await standardOutputTask;
        var standardError = await standardErrorTask;

        if (process.ExitCode != 0)
        {
            var details = string.IsNullOrWhiteSpace(standardError) ? standardOutput : standardError;
            throw new InvalidOperationException($"Piper failed to generate speech. {details.Trim()}");
        }

        if (!File.Exists(outputPath))
        {
            throw new InvalidOperationException("Piper finished without creating an audio file.");
        }
    }

    private async Task PlayAudioAsync(string audioPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new AudioFileReader(audioPath);
        using var outputDevice = new WaveOutEvent();
        var completion = new TaskCompletionSource<StoppedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<StoppedEventArgs> playbackStopped = (_, eventArgs) => completion.TrySetResult(eventArgs);
        outputDevice.PlaybackStopped += playbackStopped;
        try
        {
            outputDevice.Init(reader);
            cancellationToken.ThrowIfCancellationRequested();
            outputDevice.Play();
            using var cancellationRegistration = cancellationToken.Register(() => TryStop(outputDevice));
            using var progressCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var progressTask = PublishProgressAsync(progressCancellation.Token);
            try
            {
                var result = await completion.Task;
                cancellationToken.ThrowIfCancellationRequested();
                if (result.Exception is not null)
                {
                    throw result.Exception;
                }
            }
            finally
            {
                progressCancellation.Cancel();
                try
                {
                    await progressTask;
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
        finally
        {
            outputDevice.PlaybackStopped -= playbackStopped;
        }
    }

    private async Task PublishProgressAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(180));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            SpeechProgress?.Invoke();
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private static void TryStop(WaveOutEvent outputDevice)
    {
        try
        {
            outputDevice.Stop();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string? FindExecutable(string voicesDirectory)
    {
        var candidates = new List<string>
        {
            Path.Combine(Directory.GetParent(voicesDirectory)?.FullName ?? voicesDirectory, "piper.exe")
        };

        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory.Trim(), "piper.exe")));

        foreach (var root in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Python"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "Programs", "Python")
                 })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            candidates.AddRange(Directory.EnumerateDirectories(root, "Python*", SearchOption.TopDirectoryOnly)
                .Select(directory => Path.Combine(directory, "Scripts", "piper.exe")));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    public event Action? SpeechProgress;
}