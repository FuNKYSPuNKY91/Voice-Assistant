using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NAudio.Wave;
using VoiceAssistant.Models;
using VoiceAssistant.Services;

namespace VoiceAssistant;

public partial class MainWindow : Window
{
    private readonly MicrophoneCaptureService _microphoneCapture = new();
    private readonly WindowsSpeechService _speech = new();
    private readonly WhisperSpeechService _whisper = new();
    private readonly OllamaChatClient _ollama = new();
    private readonly List<ChatMessage> _conversation = [];
    private readonly ObservableCollection<ConversationEntry> _conversationEntries = [];
    private readonly CancellationTokenSource _windowCancellation = new();
    private CancellationTokenSource? _speechCancellation;
    private byte[]? _recordedAudio;
    private WaveOutEvent? _previewPlayer;
    private WaveFileReader? _previewReader;
    private bool _isBusy;
    private bool _isRefreshingModels;

    public MainWindow()
    {
        InitializeComponent();
        ConversationItems.ItemsSource = _conversationEntries;
        TranscriptionSelector.ItemsSource = new[] { "Windows speech recognition", "Whisper (local)" };
        TranscriptionSelector.SelectedIndex = 0;
        _microphoneCapture.InputLevelChanged += MicrophoneCapture_InputLevelChanged;
        RefreshMicrophones();
        RefreshVoices();
        ThemeToggle.IsChecked = true;
        UpdateModelControls();
        UpdateTranscriptionControls();
        UpdateRecordingPreviewControls();
        Loaded += MainWindow_Loaded;
    }

    protected override void OnClosed(EventArgs e)
    {
        _speechCancellation?.Cancel();
        StopPreviewPlayback();
        _microphoneCapture.InputLevelChanged -= MicrophoneCapture_InputLevelChanged;
        _windowCancellation.Cancel();
        _windowCancellation.Dispose();
        _microphoneCapture.Dispose();
        _ollama.Dispose();
        base.OnClosed(e);
    }

    private void RefreshMicrophones_Click(object sender, RoutedEventArgs e) => RefreshMicrophones();

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e) => await RefreshModelsAsync();

    private async void RefreshModels_Click(object sender, RoutedEventArgs e) => await RefreshModelsAsync();

    private async Task RefreshModelsAsync()
    {
        if (_isRefreshingModels || _isBusy || _microphoneCapture.IsRecording)
        {
            return;
        }

        _isRefreshingModels = true;
        UpdateModelControls();
        try
        {
            var previousSelection = ModelSelector.SelectedItem as string;
            var models = await _ollama.GetInstalledModelsAsync(_windowCancellation.Token);
            if (_windowCancellation.IsCancellationRequested)
            {
                return;
            }

            ModelSelector.ItemsSource = models;
            ModelSelector.SelectedItem = models.FirstOrDefault(model =>
                                                 model.Equals(previousSelection, StringComparison.OrdinalIgnoreCase))
                                             ?? models.FirstOrDefault(model =>
                                                 model.Equals(_ollama.Model, StringComparison.OrdinalIgnoreCase))
                                             ?? models.FirstOrDefault();

            StatusText.Text = models.Count == 0
                ? "No Ollama models are installed. Run 'ollama pull qwen3:8b', then choose Refresh models."
                : $"Found {models.Count} installed Ollama model(s). Selected {ModelSelector.SelectedItem}.";
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't list Ollama models: {exception.Message} " +
                              "The previous model list was kept; start Ollama and choose Refresh models to retry.";
        }
        finally
        {
            _isRefreshingModels = false;
            UpdateModelControls();
        }
    }

    private void UpdateModelControls(bool? isRecording = null)
    {
        var canChangeModel = !_isBusy && !(isRecording ?? _microphoneCapture.IsRecording) && !_isRefreshingModels;
        ModelSelector.IsEnabled = canChangeModel && ModelSelector.Items.Count > 0;
        RefreshModelsButton.IsEnabled = canChangeModel;
    }

    private void RefreshVoices()
    {
        try
        {
            var voices = _speech.GetInstalledVoices(out var defaultVoiceName);
            VoiceSelector.ItemsSource = voices;
            VoiceSelector.SelectedItem = voices.FirstOrDefault(voice =>
                                               voice.Equals(defaultVoiceName, StringComparison.OrdinalIgnoreCase))
                                           ?? voices.FirstOrDefault();
            VoiceSelector.IsEnabled = voices.Count > 0;
            if (voices.Count == 0)
            {
                StatusText.Text = "No enabled Microsoft speech voices were found. Typed chat remains available.";
            }
        }
        catch (Exception exception)
        {
            VoiceSelector.ItemsSource = Array.Empty<string>();
            VoiceSelector.IsEnabled = false;
            StatusText.Text = $"Couldn't list Windows speech voices: {exception.Message} Typed chat remains available.";
        }
    }

    private void ThemeToggle_Changed(object sender, RoutedEventArgs e)
    {
        var isDark = ThemeToggle.IsChecked == true;
        SetThemeBrush("WindowBackgroundBrush", isDark ? Color.FromRgb(23, 26, 33) : Color.FromRgb(247, 248, 250));
        SetThemeBrush("SurfaceBrush", isDark ? Color.FromRgb(32, 36, 45) : Colors.White);
        SetThemeBrush("PrimaryTextBrush", isDark ? Color.FromRgb(237, 240, 246) : Color.FromRgb(23, 32, 46));
        SetThemeBrush("SecondaryTextBrush", isDark ? Color.FromRgb(173, 182, 197) : Color.FromRgb(91, 100, 114));
        SetThemeBrush("ControlBorderBrush", isDark ? Color.FromRgb(59, 67, 81) : Color.FromRgb(215, 220, 227));
        SetThemeBrush("ControlBackgroundBrush", isDark ? Color.FromRgb(41, 47, 58) : Colors.White);
        SetThemeBrush("ControlForegroundBrush", isDark ? Color.FromRgb(243, 244, 246) : Color.FromRgb(23, 32, 46));
        SetThemeBrush("ConversationEntryBrush", isDark ? Color.FromRgb(41, 47, 58) : Colors.White);
    }

    private static void SetThemeBrush(string key, Color color) =>
        Application.Current.Resources[key] = new SolidColorBrush(color);

    private void MicrophoneSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var previousChannel = (ChannelSelector.SelectedItem as MicrophoneChannel)?.ChannelNumber;
        var microphone = MicrophoneSelector.SelectedItem as MicrophoneDevice;
        var channels = microphone is null
            ? Array.Empty<MicrophoneChannel>()
            : Enumerable.Range(1, microphone.ChannelCount).Select(number => new MicrophoneChannel(number)).ToArray();

        ChannelSelector.ItemsSource = channels;
        ChannelSelector.SelectedItem = channels.FirstOrDefault(channel => channel.ChannelNumber == previousChannel)
                                       ?? channels.FirstOrDefault();
        ChannelSelector.IsEnabled = microphone is not null;
    }

    private void MicrophoneCapture_InputLevelChanged(float level)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            AudioLevelBar.Value = level;
            AudioLevelText.Text = $"Mic level: {Math.Round(level)}%";
        }));
    }

    private void UpdateTranscriptionControls()
    {
        var canChangeTranscription = !_isBusy && !_microphoneCapture.IsRecording;
        TranscriptionSelector.IsEnabled = canChangeTranscription;
        DownloadWhisperModelButton.Content = _whisper.IsModelAvailable ? "Whisper model ready" : "Download Whisper model";
        DownloadWhisperModelButton.IsEnabled = canChangeTranscription && !_whisper.IsModelAvailable;
    }

    private void UpdateRecordingPreviewControls()
    {
        var hasRecording = _recordedAudio is not null;
        var canReview = hasRecording && !_isBusy && !_microphoneCapture.IsRecording;
        PlayRecordingButton.IsEnabled = canReview;
        DiscardRecordingButton.IsEnabled = canReview;
        TranscribeRecordingButton.IsEnabled = canReview;
    }

    private void PlayRecording_Click(object sender, RoutedEventArgs e)
    {
        if (_previewPlayer is not null)
        {
            StopPreviewPlayback();
            return;
        }

        if (_recordedAudio is null)
        {
            return;
        }

        try
        {
            _previewReader = new WaveFileReader(new MemoryStream(_recordedAudio, false));
            _previewPlayer = new WaveOutEvent();
            _previewPlayer.PlaybackStopped += PreviewPlaybackStopped;
            _previewPlayer.Init(_previewReader);
            PlayRecordingButton.Content = "Stop preview";
            _previewPlayer.Play();
        }
        catch (Exception exception)
        {
            StopPreviewPlayback();
            StatusText.Text = $"Couldn't play the recording preview: {exception.Message}";
        }
    }

    private void PreviewPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(sender, _previewPlayer))
            {
                StopPreviewPlayback();
            }
        }));
    }

    private void StopPreviewPlayback()
    {
        var player = _previewPlayer;
        _previewPlayer = null;
        if (player is not null)
        {
            player.PlaybackStopped -= PreviewPlaybackStopped;
            player.Stop();
            player.Dispose();
        }

        _previewReader?.Dispose();
        _previewReader = null;
        PlayRecordingButton.Content = "Play preview";
    }

    private void DiscardRecording_Click(object sender, RoutedEventArgs e)
    {
        StopPreviewPlayback();
        _recordedAudio = null;
        UpdateRecordingPreviewControls();
        StatusText.Text = "Recording discarded. Choose Start recording or type a message.";
    }

    private void TranscriptionSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateTranscriptionControls();
    }

    private async void DownloadWhisperModel_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _microphoneCapture.IsRecording || _whisper.IsModelAvailable)
        {
            return;
        }

        SetBusyState(true);
        StatusText.Text = "Downloading the Whisper English model (~148 MB)…";
        try
        {
            await Task.Run(() => _whisper.DownloadModelAsync(_windowCancellation.Token));
            StatusText.Text = "Whisper model is ready. Record a clip and choose Whisper (local) to transcribe.";
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't download the Whisper model: {exception.Message}";
        }
        finally
        {
            SetBusyState(false);
            UpdateTranscriptionControls();
        }
    }

    private void RefreshMicrophones()
    {
        var selected = MicrophoneSelector.SelectedItem as MicrophoneDevice;
        try
        {
            var devices = MicrophoneCaptureService.GetInputDevices();
            MicrophoneSelector.ItemsSource = devices;
            MicrophoneSelector.SelectedItem = devices.FirstOrDefault(device => device.DeviceNumber == selected?.DeviceNumber)
                                               ?? devices.FirstOrDefault();
            StartRecordingButton.IsEnabled = devices.Count > 0;
            if (devices.Count == 0)
            {
                StatusText.Text = "No microphone was found. Connect a microphone and choose Refresh, or type a message instead.";
            }
        }
        catch (Exception exception)
        {
            MicrophoneSelector.ItemsSource = Array.Empty<MicrophoneDevice>();
            StartRecordingButton.IsEnabled = false;
            StatusText.Text = $"Couldn't list microphones: {exception.Message} You can still type a message.";
        }
    }

    private async void StartRecording_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (_microphoneCapture.IsRecording)
        {
            await StopRecordingAsync();
            return;
        }

        if (ModelSelector.SelectedItem is not string)
        {
            StatusText.Text = "Select an installed Ollama model before recording, or install one and choose Refresh models.";
            return;
        }

        if (MicrophoneSelector.SelectedItem is not MicrophoneDevice microphone)
        {
            StatusText.Text = "Select an available microphone first.";
            return;
        }

        if (ChannelSelector.SelectedItem is not MicrophoneChannel channel)
        {
            StatusText.Text = "Select an available microphone channel first.";
            return;
        }

        if (IsWhisperSelected && !_whisper.IsModelAvailable)
        {
            StatusText.Text = "Download the Whisper model with the button above before recording with Whisper.";
            return;
        }

        if (!IsWhisperSelected && !WindowsSpeechService.HasEnglishRecognizer(out var recognizerMessage))
        {
            StatusText.Text = recognizerMessage;
            return;
        }

        try
        {
            StopPreviewPlayback();
            _recordedAudio = null;
            AudioLevelBar.Value = 0;
            AudioLevelText.Text = "Mic level: 0%";
            UpdateRecordingPreviewControls();
            _microphoneCapture.StartRecording(microphone.DeviceNumber, channel.ChannelNumber);
            SetRecordingState(true);
            StatusText.Text = $"Recording from {microphone.Name}, input {channel.ChannelNumber}. Watch the level meter, then stop to preview.";
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't start microphone recording: {exception.Message}";
        }
    }

    private async Task StopRecordingAsync()
    {
        SetBusyState(true);
        try
        {
            var audio = await _microphoneCapture.StopRecordingAsync();
            SetRecordingState(false);
            _recordedAudio = audio;
            AudioLevelBar.Value = 0;
            AudioLevelText.Text = "Mic level: 0%";
            UpdateRecordingPreviewControls();
            StatusText.Text = "Recording ready. Play the preview, discard it, or choose Transcribe & send.";
        }
        catch (Exception exception)
        {
            SetRecordingState(false);
            StatusText.Text = exception.Message;
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private async void TranscribeRecording_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _recordedAudio is null)
        {
            return;
        }

        var audio = _recordedAudio;
        var useWhisper = IsWhisperSelected;
        SetBusyState(true);
        StatusText.Text = useWhisper ? "Transcribing locally with Whisper…" : "Transcribing with Windows speech recognition…";
        try
        {
            var recognizedText = await Task.Run(async () => useWhisper
                ? await _whisper.TranscribeAsync(audio, _windowCancellation.Token)
                : _speech.Transcribe(audio));
            MessageInput.Text = recognizedText;
            _recordedAudio = null;
            UpdateRecordingPreviewControls();
            await SendMessageAsync(recognizedText);
        }
        catch (Exception exception)
        {
            StatusText.Text = exception.Message;
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private async void SendButton_Click(object sender, RoutedEventArgs e) => await SendMessageAsync(MessageInput.Text);

    private async void MessageInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            return;
        }

        e.Handled = true;
        if (SendButton.IsEnabled)
        {
            await SendMessageAsync(MessageInput.Text);
        }
    }

    private void StopSpeaking_Click(object sender, RoutedEventArgs e)
    {
        var speechCancellation = _speechCancellation;
        if (speechCancellation is null)
        {
            return;
        }

        StopSpeakingButton.IsEnabled = false;
        StatusText.Text = "Stopping speech…";
        speechCancellation.Cancel();
    }

    private async void ReplayReply_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string reply })
        {
            return;
        }

        SetBusyState(true);
        try
        {
            await SpeakReplyAsync(reply);
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private async Task SendMessageAsync(string message)
    {
        message = message.Trim();
        if (message.Length == 0)
        {
            StatusText.Text = "Say something or type a message first.";
            return;
        }

        if (ModelSelector.SelectedItem is not string model)
        {
            StatusText.Text = "No installed Ollama model is selected. Install a model and choose Refresh models.";
            return;
        }

        SetBusyState(true);
        StatusText.Text = "Asking Ollama…";
        try
        {
            var reply = await _ollama.GetReplyAsync(_conversation, message, model);
            _conversation.Add(new ChatMessage("user", message));
            _conversation.Add(new ChatMessage("assistant", reply));
            _conversationEntries.Add(new ConversationEntry("user", $"You: {message}", message));
            _conversationEntries.Add(new ConversationEntry("assistant", $"{model}: {reply}", reply));
            ConversationScroll.ScrollToEnd();
            MessageInput.Clear();
            await SpeakReplyAsync(reply);
        }
        catch (Exception exception)
        {
            StatusText.Text = exception.Message;
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private async Task SpeakReplyAsync(string reply)
    {
        StatusText.Text = "Speaking reply aloud…";
        using var speechCancellation = new CancellationTokenSource();
        _speechCancellation = speechCancellation;
        StopSpeakingButton.IsEnabled = true;
        try
        {
            await _speech.SpeakAsync(reply, VoiceSelector.SelectedItem as string, speechCancellation.Token);
            StatusText.Text = "Ready.";
        }
        catch (OperationCanceledException) when (speechCancellation.IsCancellationRequested)
        {
            StatusText.Text = "Speech stopped. The reply remains in the conversation.";
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Reply received, but Windows couldn't speak it: {exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(_speechCancellation, speechCancellation))
            {
                _speechCancellation = null;
            }

            StopSpeakingButton.IsEnabled = false;
        }
    }

    private void SetBusyState(bool isBusy)
    {
        _isBusy = isBusy;
        SendButton.IsEnabled = !isBusy;
        MessageInput.IsEnabled = !isBusy;
        VoiceSelector.IsEnabled = !isBusy && !_microphoneCapture.IsRecording && VoiceSelector.Items.Count > 0;
        StopSpeakingButton.IsEnabled = false;
        MicrophoneSelector.IsEnabled = !isBusy && !_microphoneCapture.IsRecording;
        ChannelSelector.IsEnabled = !isBusy && !_microphoneCapture.IsRecording && MicrophoneSelector.SelectedItem is MicrophoneDevice;
        RefreshMicrophonesButton.IsEnabled = !isBusy && !_microphoneCapture.IsRecording;
        StartRecordingButton.IsEnabled = !isBusy && (_microphoneCapture.IsRecording || MicrophoneSelector.Items.Count > 0);
        UpdateModelControls();
        UpdateTranscriptionControls();
        UpdateRecordingPreviewControls();
    }

    private void SetRecordingState(bool isRecording)
    {
        VoiceSelector.IsEnabled = !isRecording && !_isBusy && VoiceSelector.Items.Count > 0;
        MicrophoneSelector.IsEnabled = !isRecording;
        ChannelSelector.IsEnabled = !isRecording && MicrophoneSelector.SelectedItem is MicrophoneDevice;
        RefreshMicrophonesButton.IsEnabled = !isRecording;
        StartRecordingButton.Content = isRecording ? "Stop recording" : "Start recording";
        StartRecordingButton.IsEnabled = !_isBusy && (isRecording || MicrophoneSelector.Items.Count > 0);
        UpdateModelControls(isRecording);
        UpdateTranscriptionControls();
        UpdateRecordingPreviewControls();
        if (isRecording)
        {
            SendButton.IsEnabled = false;
            MessageInput.IsEnabled = false;
        }
    }

    private bool IsWhisperSelected => TranscriptionSelector.SelectedItem as string == "Whisper (local)";

    private sealed record ConversationEntry(string Role, string Content, string SpeechText);
}