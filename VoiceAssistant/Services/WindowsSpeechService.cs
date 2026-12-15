using System.IO;
using System.Globalization;
using System.Speech.Recognition;
using System.Speech.Synthesis;

namespace VoiceAssistant.Services;

public sealed class WindowsSpeechService
{
    public IReadOnlyList<string> GetInstalledVoices(out string defaultVoiceName)
    {
        using var synthesizer = new SpeechSynthesizer();
        defaultVoiceName = synthesizer.Voice.Name;
        return synthesizer.GetInstalledVoices()
            .Where(voice => voice.Enabled)
            .Select(voice => voice.VoiceInfo.Name)
            .ToArray();
    }

    public string Transcribe(byte[] waveAudio)
    {
        var recognizer = GetEnglishRecognizer();
        using var speechRecognition = new SpeechRecognitionEngine(recognizer);
        using var audio = new MemoryStream(waveAudio);
        speechRecognition.LoadGrammar(new DictationGrammar());
        speechRecognition.SetInputToWaveStream(audio);

        var result = speechRecognition.Recognize();
        if (string.IsNullOrWhiteSpace(result?.Text))
        {
            throw new InvalidOperationException("I couldn't recognize any speech. Check your microphone and try again.");
        }

        return result.Text.Trim();
    }

    public async Task SpeakAsync(string text, string? voiceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var synthesizer = new SpeechSynthesizer();
        if (!string.IsNullOrWhiteSpace(voiceName))
        {
            synthesizer.SelectVoice(voiceName);
        }

        var completion = new TaskCompletionSource<SpeakCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<SpeakCompletedEventArgs> speakCompleted = (_, eventArgs) => completion.TrySetResult(eventArgs);
        synthesizer.SpeakCompleted += speakCompleted;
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
        }
    }

    public static bool HasEnglishRecognizer(out string message)
    {
        try
        {
            _ = GetEnglishRecognizer();
            message = string.Empty;
            return true;
        }
        catch (InvalidOperationException exception)
        {
            message = exception.Message;
            return false;
        }
    }

    private static RecognizerInfo GetEnglishRecognizer()
    {
        var recognizers = SpeechRecognitionEngine.InstalledRecognizers();
        var recognizer = recognizers.FirstOrDefault(info => info.Culture.Name.Equals("en-US", StringComparison.OrdinalIgnoreCase))
                         ?? recognizers.FirstOrDefault(info => info.Culture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase));

        return recognizer ?? throw new InvalidOperationException(
            "Windows does not have an English speech recognizer installed. Add English speech recognition in Windows Settings > Time & language > Speech, then restart the app.");
    }
}