using System.Speech.Synthesis;

namespace VoiceAssistant.Services;

public sealed class WindowsSpeechService
{
    public const string EngineName = "Microsoft";

    public event Action? SpeechProgress;
    public IReadOnlyList<string> GetInstalledVoices(out string defaultVoiceName)
    {
        using var synthesizer = new SpeechSynthesizer();
        defaultVoiceName = synthesizer.Voice.Name;
        return synthesizer.GetInstalledVoices()
            .Where(voice => voice.Enabled)
            .Select(voice => voice.VoiceInfo.Name)
            .ToArray();
    }

    public async Task SpeakAsync(string text, string? voiceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        text = SpeechTextFormatter.FormatForSpeech(text);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        using var synthesizer = new SpeechSynthesizer();
        if (!string.IsNullOrWhiteSpace(voiceName))
        {
            synthesizer.SelectVoice(voiceName);
        }

        var completion = new TaskCompletionSource<SpeakCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<SpeakCompletedEventArgs> speakCompleted = (_, eventArgs) => completion.TrySetResult(eventArgs);
        EventHandler<SpeakProgressEventArgs> speakProgress = (_, _) => SpeechProgress?.Invoke();
        synthesizer.SpeakCompleted += speakCompleted;
        synthesizer.SpeakProgress += speakProgress;
        var startLock = new object();
        var started = false;
        using var cancellationRegistration = cancellationToken.Register(() =>
        {
            lock (startLock)
            {
                if (!started)
                {
                    return;
                }

                try
                {
                    synthesizer.SpeakAsyncCancelAll();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        });

        try
        {
            lock (startLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                started = true;
                synthesizer.SpeakAsync(text);
            }

            var result = await completion.Task;
            if (result.Error is not null)
            {
                throw result.Error;
            }

            if (result.Cancelled)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }
        finally
        {
            synthesizer.SpeakCompleted -= speakCompleted;
            synthesizer.SpeakProgress -= speakProgress;
        }
    }
}