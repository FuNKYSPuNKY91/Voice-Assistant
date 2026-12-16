using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using VoiceAssistant.Models;
using VoiceAssistant.Services;

namespace VoiceAssistant;

public partial class MainWindow : Window
{
    private readonly MicrophoneCaptureService _microphoneCapture = new();
    private readonly WindowsSpeechService _speech = new();
    private readonly PiperSpeechService _piperSpeech;
    private readonly WhisperSpeechService _whisper = new();
    private readonly OllamaChatClient _ollama = new();
    private readonly List<ChatMessage> _conversation = [];
    private readonly ObservableCollection<ConversationEntry> _conversationEntries = [];
    private readonly ObservableCollection<double> _visualizerHeights = [];
    private readonly VoiceActivityDetector _handsFreeActivityDetector = new();
    private readonly CancellationTokenSource _windowCancellation = new();
    private readonly AxisAngleRotation3D _ufoRotation = new(new Vector3D(0, 1, 0), 0);
    private readonly DispatcherTimer _visualizerTimer;
    private readonly DispatcherTimer _handsFreeTimer;
    private readonly DispatcherTimer _ufoSpinTimer;
    private readonly UserSettingsStore _settingsStore;
    private UserSettings _settings = new();
    private CancellationTokenSource? _speechCancellation;
    private bool _isBusy;
    private bool _isRefreshingModels;
    private bool _isSpeaking;
    private bool _handsFreeEnabled;
    private int _handsFreeInterruptionPending;
    private float _speechActivity;
    private double _visualizerPhase;

    public MainWindow()
        : this(new UserSettingsStore(), new PiperSpeechService())
    {
    }

    public MainWindow(UserSettingsStore settingsStore)
        : this(settingsStore, new PiperSpeechService())
    {
    }

    public MainWindow(UserSettingsStore settingsStore, PiperSpeechService piperSpeech)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(piperSpeech);
        _settingsStore = settingsStore;
        _piperSpeech = piperSpeech;
        InitializeComponent();
        _settings = _settingsStore.Load();
        InitializeUfo();
        ConversationItems.ItemsSource = _conversationEntries;
        VisualizerBars.ItemsSource = _visualizerHeights;
        for (var index = 0; index < 20; index++)
        {
            _visualizerHeights.Add(2);
        }

        _visualizerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _visualizerTimer.Tick += VisualizerTimer_Tick;
        _handsFreeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _handsFreeTimer.Tick += HandsFreeTimer_Tick;
        _ufoSpinTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _ufoSpinTimer.Tick += UfoSpinTimer_Tick;
        _ufoSpinTimer.Start();
        _speech.SpeechProgress += Speech_SpeechProgress;
        _piperSpeech.SpeechProgress += Speech_SpeechProgress;
        _microphoneCapture.InputLevelChanged += MicrophoneCapture_InputLevelChanged;
        RefreshMicrophones();
        SpeechEngineSelector.ItemsSource = new[] { WindowsSpeechService.EngineName, PiperSpeechService.EngineName };
        SpeechEngineSelector.SelectedItem = string.Equals(_settings.SpeechEngine, PiperSpeechService.EngineName,
            StringComparison.OrdinalIgnoreCase)
            ? PiperSpeechService.EngineName
            : WindowsSpeechService.EngineName;
        RefreshVoices();
        ThemeToggle.IsChecked = _settings.IsDarkMode;
        ApplyTheme(_settings.IsDarkMode);
        UpdateModelControls();
        UpdateRecordingButtonState();
        UpdateHandsFreeButtonState();
        Loaded += MainWindow_Loaded;
    }

    protected override void OnClosed(EventArgs e)
    {
        SaveSettings();
        _speechCancellation?.Cancel();
        _visualizerTimer.Stop();
        _handsFreeTimer.Stop();
        _ufoSpinTimer.Stop();
        _speech.SpeechProgress -= Speech_SpeechProgress;
        _piperSpeech.SpeechProgress -= Speech_SpeechProgress;
        _microphoneCapture.InputLevelChanged -= MicrophoneCapture_InputLevelChanged;
        _windowCancellation.Cancel();
        _windowCancellation.Dispose();
        _microphoneCapture.Dispose();
        _ollama.Dispose();
        base.OnClosed(e);
    }

    private void RefreshMicrophones_Click(object sender, RoutedEventArgs e) => RefreshMicrophones();

    private void InitializeUfo()
    {
        var scene = new Model3DGroup();
        scene.Children.Add(new AmbientLight(Color.FromRgb(95, 105, 105)));
        scene.Children.Add(new DirectionalLight(Colors.White, new Vector3D(-1, -2, -3)));
        scene.Children.Add(new DirectionalLight(Color.FromRgb(124, 255, 40), new Vector3D(1, -0.5, 2)));

        var craftTransform = new Transform3DGroup();
        craftTransform.Children.Add(new ScaleTransform3D(1.25, 1.25, 1.25));
        craftTransform.Children.Add(new RotateTransform3D(_ufoRotation));
        var craft = new Model3DGroup { Transform = craftTransform };
        var sphere = CreateSphereMesh(36, 20);
        var hullMaterial = CreateMaterial(Color.FromRgb(58, 65, 64), Color.FromRgb(205, 220, 213), 48);
        var upperHullMaterial = CreateMaterial(Color.FromRgb(79, 88, 83), Color.FromRgb(225, 238, 230), 56);
        var domeMaterial = CreateMaterial(Color.FromRgb(35, 112, 75), Color.FromRgb(170, 255, 200), 72);
        var accentColor = Color.FromRgb(124, 255, 0);
        var glowMaterial = CreateGlowMaterial(accentColor);
        var middleGlowMaterial = CreateGlowMaterial(Color.FromArgb(115, accentColor.R, accentColor.G, accentColor.B));
        var outerGlowMaterial = CreateGlowMaterial(Color.FromArgb(55, accentColor.R, accentColor.G, accentColor.B));

        craft.Children.Add(CreateEllipsoid(sphere, hullMaterial, new Vector3D(1.08, 0.12, 0.76), new Point3D(0, 0, 0)));
        craft.Children.Add(CreateEllipsoid(sphere, upperHullMaterial, new Vector3D(0.88, 0.07, 0.59), new Point3D(0, 0.075, 0)));
        craft.Children.Add(new GeometryModel3D
        {
            Geometry = CreateDomeMesh(0.43, 0.29, 0.34, 36, 12),
            Material = domeMaterial,
            BackMaterial = domeMaterial,
            Transform = new TranslateTransform3D(0, 0.105, 0)
        });
        craft.Children.Add(new GeometryModel3D
        {
            Geometry = CreateTorusMesh(1.02, 0.72, 0.085, 0.055, 0, 64, 10),
            Material = outerGlowMaterial,
            BackMaterial = outerGlowMaterial
        });
        craft.Children.Add(new GeometryModel3D
        {
            Geometry = CreateTorusMesh(1.0, 0.70, 0.052, 0.032, 0, 64, 10),
            Material = middleGlowMaterial,
            BackMaterial = middleGlowMaterial
        });
        craft.Children.Add(new GeometryModel3D
        {
            Geometry = CreateTorusMesh(0.99, 0.69, 0.025, 0.015, 0, 64, 10),
            Material = glowMaterial,
            BackMaterial = glowMaterial
        });
        craft.Children.Add(new GeometryModel3D
        {
            Geometry = CreateTorusMesh(0.45, 0.35, 0.012, 0.012, 0.11, 48, 8),
            Material = glowMaterial,
            BackMaterial = glowMaterial
        });

        for (var index = 0; index < 6; index++)
        {
            var angle = index * Math.PI / 3;
            var x = 0.82 * Math.Cos(angle);
            var z = 0.58 * Math.Sin(angle);
            craft.Children.Add(CreateEllipsoid(sphere, outerGlowMaterial, new Vector3D(0.105, 0.07, 0.105), new Point3D(x, 0.04, z)));
            craft.Children.Add(CreateEllipsoid(sphere, glowMaterial, new Vector3D(0.055, 0.035, 0.055), new Point3D(x, 0.04, z)));
        }

        scene.Children.Add(craft);
        UfoViewport.Children.Add(new ModelVisual3D { Content = scene });
    }

    private void UfoSpinTimer_Tick(object? sender, EventArgs e) =>
        _ufoRotation.Angle = (_ufoRotation.Angle + 2.4) % 360;

    private static GeometryModel3D CreateEllipsoid(MeshGeometry3D sphere, Material material, Vector3D scale, Point3D center)
    {
        var transform = new Transform3DGroup();
        transform.Children.Add(new ScaleTransform3D(scale));
        transform.Children.Add(new TranslateTransform3D(center.X, center.Y, center.Z));
        return new GeometryModel3D
        {
            Geometry = sphere,
            Material = material,
            BackMaterial = material,
            Transform = transform
        };
    }

    private static Material CreateMaterial(Color diffuseColor, Color specularColor, double specularPower)
    {
        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(new SolidColorBrush(diffuseColor)));
        material.Children.Add(new SpecularMaterial(new SolidColorBrush(specularColor), specularPower));
        return material;
    }

    private static Material CreateGlowMaterial(Color color)
    {
        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(new SolidColorBrush(color)));
        material.Children.Add(new EmissiveMaterial(new SolidColorBrush(color)));
        return material;
    }

    private static MeshGeometry3D CreateSphereMesh(int segments, int stacks)
    {
        var mesh = new MeshGeometry3D();
        for (var stack = 0; stack <= stacks; stack++)
        {
            var phi = Math.PI * stack / stacks;
            var y = Math.Cos(phi);
            var ringRadius = Math.Sin(phi);
            for (var segment = 0; segment <= segments; segment++)
            {
                var theta = 2 * Math.PI * segment / segments;
                var normal = new Vector3D(ringRadius * Math.Cos(theta), y, ringRadius * Math.Sin(theta));
                mesh.Positions.Add(new Point3D(normal.X, normal.Y, normal.Z));
                mesh.Normals.Add(normal);
            }
        }

        AddGridTriangles(mesh, segments, stacks);
        return mesh;
    }

    private static MeshGeometry3D CreateDomeMesh(double radiusX, double height, double radiusZ, int segments, int stacks)
    {
        var mesh = new MeshGeometry3D();
        for (var stack = 0; stack <= stacks; stack++)
        {
            var phi = Math.PI * 0.5 * stack / stacks;
            var ringRadius = Math.Sin(phi);
            var vertical = Math.Cos(phi);
            for (var segment = 0; segment <= segments; segment++)
            {
                var theta = 2 * Math.PI * segment / segments;
                var x = radiusX * ringRadius * Math.Cos(theta);
                var y = height * vertical;
                var z = radiusZ * ringRadius * Math.Sin(theta);
                var normal = new Vector3D(x / (radiusX * radiusX), y / (height * height), z / (radiusZ * radiusZ));
                normal.Normalize();
                mesh.Positions.Add(new Point3D(x, y, z));
                mesh.Normals.Add(normal);
            }
        }

        AddGridTriangles(mesh, segments, stacks);
        return mesh;
    }

    private static MeshGeometry3D CreateTorusMesh(double radiusX, double radiusZ, double tubeRadius, double tubeHeight,
        double centerY, int majorSegments, int minorSegments)
    {
        var mesh = new MeshGeometry3D();
        for (var major = 0; major <= majorSegments; major++)
        {
            var theta = 2 * Math.PI * major / majorSegments;
            for (var minor = 0; minor <= minorSegments; minor++)
            {
                var phi = 2 * Math.PI * minor / minorSegments;
                var ring = 1 + tubeRadius * Math.Cos(phi);
                var x = radiusX * ring * Math.Cos(theta);
                var y = centerY + tubeHeight * Math.Sin(phi);
                var z = radiusZ * ring * Math.Sin(theta);
                var normal = new Vector3D(Math.Cos(phi) * Math.Cos(theta), Math.Sin(phi), Math.Cos(phi) * Math.Sin(theta));
                normal.Normalize();
                mesh.Positions.Add(new Point3D(x, y, z));
                mesh.Normals.Add(normal);
            }
        }

        AddGridTriangles(mesh, minorSegments, majorSegments);
        return mesh;
    }

    private static void AddGridTriangles(MeshGeometry3D mesh, int columns, int rows)
    {
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var first = row * (columns + 1) + column;
                var nextRow = first + columns + 1;
                mesh.TriangleIndices.Add(first);
                mesh.TriangleIndices.Add(first + 1);
                mesh.TriangleIndices.Add(nextRow);
                mesh.TriangleIndices.Add(first + 1);
                mesh.TriangleIndices.Add(nextRow + 1);
                mesh.TriangleIndices.Add(nextRow);
            }
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshModelsAsync();
        await EnsureWhisperModelAsync();
    }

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
                                                 model.Equals(_settings.OllamaModel, StringComparison.OrdinalIgnoreCase))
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
        var usePiper = IsPiperEngineSelected;
        VoiceLabel.Text = usePiper ? "Piper voice" : "Microsoft voice";
        OpenPiperVoicesFolderButton.Visibility = usePiper ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            if (usePiper)
            {
                var voices = _piperSpeech.GetInstalledVoices();
                VoiceSelector.DisplayMemberPath = nameof(PiperVoiceModel.Name);
                VoiceSelector.ItemsSource = voices;
                VoiceSelector.SelectedItem = voices.FirstOrDefault(voice =>
                    voice.Name.Equals(_settings.PiperVoice, StringComparison.OrdinalIgnoreCase))
                    ?? voices.FirstOrDefault(voice =>
                        voice.Name.Equals(PiperSpeechService.DefaultVoiceName, StringComparison.OrdinalIgnoreCase))
                    ?? voices.FirstOrDefault();
                if (!_piperSpeech.IsAvailable)
                {
                    StatusText.Text = "Piper runtime not found. Install piper-tts and make piper.exe available on PATH.";
                }
                else if (voices.Count == 0)
                {
                    StatusText.Text = $"No Piper voices found. Put each .onnx model and matching .onnx.json in {_piperSpeech.VoicesDirectory}.";
                }
            }
            else
            {
                var voices = _speech.GetInstalledVoices(out var defaultVoiceName);
                VoiceSelector.DisplayMemberPath = string.Empty;
                VoiceSelector.ItemsSource = voices;
                VoiceSelector.SelectedItem = voices.FirstOrDefault(voice =>
                                                   voice.Equals(_settings.SpeechVoice, StringComparison.OrdinalIgnoreCase))
                                               ?? voices.FirstOrDefault(voice =>
                                                   voice.Equals(defaultVoiceName, StringComparison.OrdinalIgnoreCase))
                                               ?? voices.FirstOrDefault();
                if (voices.Count == 0)
                {
                    StatusText.Text = "No enabled Microsoft speech voices were found. Typed chat remains available.";
                }
            }
        }
        catch (Exception exception)
        {
            VoiceSelector.ItemsSource = Array.Empty<string>();
            StatusText.Text = usePiper
                ? $"Couldn't list Piper voices: {exception.Message} Typed chat remains available."
                : $"Couldn't list Windows speech voices: {exception.Message} Typed chat remains available.";
        }

        UpdateVoiceControls();
    }

    private bool IsPiperEngineSelected => SpeechEngineSelector.SelectedItem as string == PiperSpeechService.EngineName;

    private void SpeechEngineSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SpeechEngineSelector.SelectedItem is not null)
        {
            RefreshVoices();
        }
    }

    private void VoiceSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsPiperEngineSelected)
        {
            _settings.PiperVoice = (VoiceSelector.SelectedItem as PiperVoiceModel)?.Name;
        }
        else
        {
            _settings.SpeechVoice = VoiceSelector.SelectedItem as string;
        }
    }

    private void RefreshVoices_Click(object sender, RoutedEventArgs e) => RefreshVoices();

    private void OpenPiperVoicesFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_piperSpeech.VoicesDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_piperSpeech.VoicesDirectory)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't open the Piper voices folder: {exception.Message}";
        }
    }

    private void ThemeToggle_Changed(object sender, RoutedEventArgs e)
    {
        ApplyTheme(ThemeToggle.IsChecked == true);
    }

    private void ApplyTheme(bool isDark)
    {
        SetThemeBrush("WindowBackgroundBrush", isDark ? Color.FromRgb(23, 26, 33) : Color.FromRgb(247, 248, 250));
        SetThemeBrush("SurfaceBrush", isDark ? Color.FromRgb(42, 42, 42) : Color.FromRgb(250, 250, 250));
        SetThemeBrush("PrimaryTextBrush", isDark ? Color.FromRgb(237, 240, 246) : Color.FromRgb(23, 32, 46));
        SetThemeBrush("SecondaryTextBrush", isDark ? Color.FromRgb(173, 182, 197) : Color.FromRgb(91, 100, 114));
        SetThemeBrush("ControlBorderBrush", isDark ? Color.FromRgb(59, 67, 81) : Color.FromRgb(215, 220, 227));
        SetThemeBrush("ControlBackgroundBrush", isDark ? Color.FromRgb(34, 34, 34) : Color.FromRgb(242, 242, 242));
        SetThemeBrush("ControlForegroundBrush", isDark ? Color.FromRgb(243, 244, 246) : Color.FromRgb(23, 32, 46));
        SetThemeBrush("ConversationEntryBrush", isDark ? Color.FromRgb(48, 48, 48) : Colors.White);
        SetThemeBrush("SendButtonForegroundBrush", isDark ? Colors.White : Colors.Black);
        SetThemeBrush("SendButtonHoverForegroundBrush", isDark ? Color.FromRgb(184, 184, 184) : Color.FromRgb(48, 48, 48));
        UpdateMicrophoneIcon();
    }

    private void RecordingMicrophone_MouseEnter(object sender, MouseEventArgs e) =>
        UpdateMicrophoneIcon(isHovered: true);

    private void RecordingMicrophone_MouseLeave(object sender, MouseEventArgs e) =>
        UpdateMicrophoneIcon(isHovered: false);

    private void SaveSettings()
    {
        var microphone = MicrophoneSelector.SelectedItem as MicrophoneDevice;
        var channel = ChannelSelector.SelectedItem as MicrophoneChannel;
        try
        {
            _settingsStore.Save(new UserSettings
            {
                IsDarkMode = ThemeToggle.IsChecked == true,
                MicrophoneDeviceNumber = microphone?.DeviceNumber,
                MicrophoneName = microphone?.Name,
                MicrophoneChannelCount = microphone?.ChannelCount,
                MicrophoneChannelNumber = channel?.ChannelNumber,
                OllamaModel = ModelSelector.SelectedItem as string,
                SpeechVoice = IsPiperEngineSelected ? _settings.SpeechVoice : VoiceSelector.SelectedItem as string,
                SpeechEngine = SpeechEngineSelector.SelectedItem as string,
                PiperVoice = IsPiperEngineSelected
                    ? (VoiceSelector.SelectedItem as PiperVoiceModel)?.Name
                    : _settings.PiperVoice
            });
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.WriteLine($"Couldn't save user settings: {exception.Message}");
        }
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

        if (_handsFreeEnabled && _microphoneCapture.IsRecording &&
            _handsFreeActivityDetector.Observe(level, DateTimeOffset.UtcNow) && _isSpeaking)
        {
            _microphoneCapture.ClearRecordingBuffer();
            Interlocked.Exchange(ref _handsFreeInterruptionPending, 1);
            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_handsFreeEnabled && _isSpeaking)
                {
                    StatusText.Text = "Listening for your interruption…";
                    _speechCancellation?.Cancel();
                }
            }));
        }

        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_microphoneCapture.IsRecording && !_isSpeaking)
            {
                VisualizerStatusText.Text = "MICROPHONE";
                DrawVisualizer(level / 100f);
            }
        }));
    }

    private async void HandsFreeTimer_Tick(object? sender, EventArgs e)
    {
        if (!_handsFreeEnabled || !_microphoneCapture.IsRecording || _isSpeaking || _isBusy)
        {
            return;
        }

        if (!_handsFreeActivityDetector.HasBeenSilentFor(DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(800)))
        {
            if (!_handsFreeActivityDetector.HasPotentialSpeech)
            {
                _microphoneCapture.ClearRecordingBuffer();
            }

            return;
        }

        _handsFreeActivityDetector.Reset();
        StatusText.Text = "Speech detected. Transcribing with Whisper…";
        await StopRecordingAsync();
    }

    private void Speech_SpeechProgress()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_isSpeaking)
            {
                _speechActivity = 1;
            }
        }));
    }

    private void VisualizerTimer_Tick(object? sender, EventArgs e)
    {
        _speechActivity = Math.Max(0.18f, _speechActivity * 0.94f);
        DrawVisualizer(_speechActivity);
    }

    private void DrawVisualizer(float intensity)
    {
        _visualizerPhase += 0.47;
        var amplitude = Math.Sqrt(Math.Clamp(intensity, 0, 1));
        var lastIndex = _visualizerHeights.Count - 1;
        for (var index = 0; index <= lastIndex; index++)
        {
            var wave = 0.2 + 0.8 * Math.Abs(Math.Sin(index * 0.62 + _visualizerPhase));
            var distanceFromCenter = Math.Abs(index - lastIndex / 2d) / Math.Max(1, lastIndex / 2d);
            var envelope = 0.25 + 0.75 * (1 - distanceFromCenter);
            _visualizerHeights[index] = 2 + amplitude * 24 * wave * envelope;
        }
    }

    private void ResetVisualizer()
    {
        _visualizerTimer.Stop();
        _isSpeaking = false;
        _speechActivity = 0;
        VisualizerStatusText.Text = "READY";
        foreach (var index in Enumerable.Range(0, _visualizerHeights.Count))
        {
            _visualizerHeights[index] = 2;
        }
    }

    private async Task EnsureWhisperModelAsync()
    {
        if (_whisper.IsModelAvailable)
        {
            UpdateRecordingButtonState();
            return;
        }

        StatusText.Text = "Downloading the Whisper English model (~148 MB)… Voice recording will be available when it finishes.";
        UpdateRecordingButtonState();
        try
        {
            await Task.Run(() => _whisper.DownloadModelAsync(_windowCancellation.Token));
            if (!_windowCancellation.IsCancellationRequested)
            {
                StatusText.Text = ModelSelector.SelectedItem is string
                    ? "Whisper model is ready. Select a microphone and channel to record."
                    : "Whisper model is ready. Install an Ollama model before recording; typed chat remains available.";
            }
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't download the Whisper model: {exception.Message} Restart the app when internet access is available to retry. Typed chat remains available.";
        }
        finally
        {
            UpdateRecordingButtonState();
        }
    }

    private void RefreshMicrophones()
    {
        var selected = MicrophoneSelector.SelectedItem as MicrophoneDevice;
        var selectedChannel = ChannelSelector.SelectedItem as MicrophoneChannel;
        try
        {
            var devices = MicrophoneCaptureService.GetInputDevices();
            MicrophoneSelector.ItemsSource = devices;
            var preferredDevice = selected ?? FindSavedMicrophone(devices);
            MicrophoneSelector.SelectedItem = devices.FirstOrDefault(device =>
                                                     preferredDevice is not null &&
                                                     device.DeviceNumber == preferredDevice.DeviceNumber &&
                                                     device.Name == preferredDevice.Name)
                                                 ?? devices.FirstOrDefault(device =>
                                                     device.Name == preferredDevice?.Name)
                                                 ?? devices.FirstOrDefault();
            if (selected is null && _settings.MicrophoneChannelNumber is int savedChannelNumber)
            {
                ChannelSelector.SelectedItem = ChannelSelector.Items
                    .OfType<MicrophoneChannel>()
                    .FirstOrDefault(channel => channel.ChannelNumber == savedChannelNumber)
                    ?? ChannelSelector.SelectedItem;
            }
            else if (selectedChannel is not null)
            {
                ChannelSelector.SelectedItem = ChannelSelector.Items
                    .OfType<MicrophoneChannel>()
                    .FirstOrDefault(channel => channel.ChannelNumber == selectedChannel.ChannelNumber)
                    ?? ChannelSelector.Items.Cast<object>().FirstOrDefault();
            }

            UpdateRecordingButtonState();
            if (devices.Count == 0)
            {
                StatusText.Text = "No microphone was found. Connect a microphone and choose Refresh, or type a message instead.";
            }
        }
        catch (Exception exception)
        {
            MicrophoneSelector.ItemsSource = Array.Empty<MicrophoneDevice>();
            UpdateRecordingButtonState();
            StatusText.Text = $"Couldn't list microphones: {exception.Message} You can still type a message.";
        }
    }

    private MicrophoneDevice? FindSavedMicrophone(IReadOnlyList<MicrophoneDevice> devices)
    {
        if (_settings.MicrophoneName is null)
        {
            return null;
        }

        var namedDevices = devices.Where(device => device.Name.Equals(_settings.MicrophoneName, StringComparison.OrdinalIgnoreCase));
        return namedDevices.FirstOrDefault(device => device.DeviceNumber == _settings.MicrophoneDeviceNumber)
               ?? namedDevices.FirstOrDefault(device => device.ChannelCount == _settings.MicrophoneChannelCount)
               ?? namedDevices.FirstOrDefault();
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

        if (TryStartMicrophoneCapture() && MicrophoneSelector.SelectedItem is MicrophoneDevice microphone &&
            ChannelSelector.SelectedItem is MicrophoneChannel channel)
        {
            StatusText.Text = $"Recording from {microphone.Name}, input {channel.ChannelNumber}. Stop recording to transcribe and send.";
        }
    }

    private async void HandsFreeButton_Click(object sender, RoutedEventArgs e)
    {
        if (HandsFreeButton.IsChecked != true)
        {
            _handsFreeEnabled = false;
            _handsFreeTimer.Stop();
            _handsFreeActivityDetector.Reset();
            if (!_isSpeaking && _microphoneCapture.IsRecording)
            {
                await StopHandsFreeCaptureAsync();
            }

            if (!_isSpeaking)
            {
                ResetVisualizer();
            }

            StatusText.Text = _isSpeaking
                ? "Hands-free mode is off. The current reply will finish playing."
                : "Hands-free mode is off.";
            UpdateHandsFreeButtonState();
            return;
        }

        if (_isBusy && !_handsFreeEnabled)
        {
            HandsFreeButton.IsChecked = false;
            return;
        }

        _handsFreeEnabled = true;
        _handsFreeActivityDetector.Reset();
        if (!_microphoneCapture.IsRecording && !TryStartMicrophoneCapture())
        {
            _handsFreeEnabled = false;
            HandsFreeButton.IsChecked = false;
            UpdateHandsFreeButtonState();
            return;
        }

        _handsFreeTimer.Start();
        StatusText.Text = "Hands-free mode is on. Speak naturally; pause briefly to send.";
        UpdateHandsFreeButtonState();
    }

    private bool TryStartMicrophoneCapture()
    {
        if (ModelSelector.SelectedItem is not string)
        {
            StatusText.Text = "Select an installed Ollama model before recording, or install one and choose Refresh models.";
            return false;
        }

        if (MicrophoneSelector.SelectedItem is not MicrophoneDevice microphone)
        {
            StatusText.Text = "Select an available microphone first.";
            return false;
        }

        if (ChannelSelector.SelectedItem is not MicrophoneChannel channel)
        {
            StatusText.Text = "Select an available microphone channel first.";
            return false;
        }

        if (!_whisper.IsModelAvailable)
        {
            StatusText.Text = "The Whisper model is downloading or unavailable. Check the download status and restart the app to retry.";
            return false;
        }

        try
        {
            _handsFreeActivityDetector.Reset();
            _microphoneCapture.StartRecording(microphone.DeviceNumber, channel.ChannelNumber);
            SetRecordingState(true);
            VisualizerStatusText.Text = "MICROPHONE";
            StatusText.Text = $"Listening on {microphone.Name}, input {channel.ChannelNumber}.";
            return true;
        }
        catch (Exception exception)
        {
            ResetVisualizer();
            StatusText.Text = $"Couldn't start microphone recording: {exception.Message}";
            return false;
        }
    }

    private async Task StopRecordingAsync()
    {
        SetBusyState(true);
        try
        {
            var audio = await _microphoneCapture.StopRecordingAsync();
            SetRecordingState(false);
            ResetVisualizer();
            StatusText.Text = "Transcribing locally with Whisper…";
            var recognizedText = await Task.Run(
                () => _whisper.TranscribeAsync(audio, _windowCancellation.Token),
                _windowCancellation.Token);
            MessageInput.Text = recognizedText;
            await SendMessageAsync(recognizedText);
        }
        catch (Exception exception)
        {
            SetRecordingState(false);
            ResetVisualizer();
            StatusText.Text = $"Couldn't transcribe or send the recording: {exception.Message}";
        }
        finally
        {
            SetBusyState(false);
            if (_handsFreeEnabled && !_microphoneCapture.IsRecording && !_windowCancellation.IsCancellationRequested)
            {
                TryStartMicrophoneCapture();
            }
        }
    }

    private async Task StopHandsFreeCaptureAsync()
    {
        if (!_microphoneCapture.IsRecording)
        {
            return;
        }

        try
        {
            await _microphoneCapture.StopRecordingAsync();
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Microphone capture stopped with an error: {exception.Message}";
        }
        finally
        {
            SetRecordingState(false);
            _handsFreeActivityDetector.Reset();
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
        _isSpeaking = true;
        _speechActivity = 0.65f;
        if (_handsFreeEnabled && !_microphoneCapture.IsRecording)
        {
            TryStartMicrophoneCapture();
        }

        StatusText.Text = "Speaking reply aloud…";
        VisualizerStatusText.Text = "AI SPEAKING";
        _visualizerTimer.Start();
        using var speechCancellation = new CancellationTokenSource();
        _speechCancellation = speechCancellation;
        StopSpeakingButton.IsEnabled = true;
        try
        {
            if (IsPiperEngineSelected)
            {
                if (VoiceSelector.SelectedItem is not PiperVoiceModel piperVoice)
                {
                    StatusText.Text = "Choose an installed Piper voice before playing speech.";
                    return;
                }

                await _piperSpeech.SpeakAsync(reply, piperVoice, speechCancellation.Token);
            }
            else
            {
                await _speech.SpeakAsync(reply, VoiceSelector.SelectedItem as string, speechCancellation.Token);
            }

            StatusText.Text = "Ready.";
        }
        catch (OperationCanceledException) when (speechCancellation.IsCancellationRequested)
        {
            StatusText.Text = "Speech stopped. The reply remains in the conversation.";
        }
        catch (Exception exception)
        {
            var engineName = IsPiperEngineSelected ? "Piper" : "Windows";
            StatusText.Text = $"Reply received, but {engineName} couldn't speak it: {exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(_speechCancellation, speechCancellation))
            {
                _speechCancellation = null;
            }

            StopSpeakingButton.IsEnabled = false;
            var wasInterruptedByVoice = Interlocked.Exchange(ref _handsFreeInterruptionPending, 0) == 1;
            ResetVisualizer();
            if (_handsFreeEnabled)
            {
                if (!wasInterruptedByVoice && _microphoneCapture.IsRecording)
                {
                    await StopHandsFreeCaptureAsync();
                }

                if (_handsFreeEnabled && !_microphoneCapture.IsRecording)
                {
                    TryStartMicrophoneCapture();
                }

                if (_microphoneCapture.IsRecording)
                {
                    VisualizerStatusText.Text = "MICROPHONE";
                }
            }
            else if (_microphoneCapture.IsRecording)
            {
                await StopHandsFreeCaptureAsync();
            }
        }
    }

    private void SetBusyState(bool isBusy)
    {
        _isBusy = isBusy;
        SendButton.IsEnabled = !isBusy;
        MessageInput.IsEnabled = !isBusy;
        UpdateVoiceControls();
        StopSpeakingButton.IsEnabled = false;
        MicrophoneSelector.IsEnabled = !isBusy && !_microphoneCapture.IsRecording;
        ChannelSelector.IsEnabled = !isBusy && !_microphoneCapture.IsRecording && MicrophoneSelector.SelectedItem is MicrophoneDevice;
        RefreshMicrophonesButton.IsEnabled = !isBusy && !_microphoneCapture.IsRecording;
        UpdateRecordingButtonState();
        UpdateHandsFreeButtonState();
        UpdateModelControls();
    }

    private void SetRecordingState(bool isRecording)
    {
        UpdateVoiceControls(isRecording);
        MicrophoneSelector.IsEnabled = !isRecording && !_isBusy;
        ChannelSelector.IsEnabled = !isRecording && !_isBusy && MicrophoneSelector.SelectedItem is MicrophoneDevice;
        RefreshMicrophonesButton.IsEnabled = !isRecording && !_isBusy;
        UpdateRecordingButtonState(isRecording);
        UpdateHandsFreeButtonState();
        UpdateModelControls(isRecording);
        if (isRecording)
        {
            VisualizerStatusText.Text = "MICROPHONE";
        }
        else if (!_isSpeaking)
        {
            ResetVisualizer();
        }

        SendButton.IsEnabled = !isRecording && !_isBusy;
        MessageInput.IsEnabled = !isRecording && !_isBusy;
    }

    private void UpdateVoiceControls(bool? isRecording = null)
    {
        var canChangeVoice = !_isBusy && !(isRecording ?? _microphoneCapture.IsRecording);
        SpeechEngineSelector.IsEnabled = canChangeVoice;
        VoiceSelector.IsEnabled = canChangeVoice && VoiceSelector.Items.Count > 0;
        RefreshVoicesButton.IsEnabled = canChangeVoice;
        OpenPiperVoicesFolderButton.IsEnabled = canChangeVoice && IsPiperEngineSelected;
    }

    private void UpdateRecordingButtonState(bool? isRecording = null)
    {
        var recording = isRecording ?? _microphoneCapture.IsRecording;
        UpdateMicrophoneIcon(recording);
        StartRecordingButton.ToolTip = recording ? "Stop recording" : "Start recording";
        StartRecordingButton.IsEnabled = !_isBusy && (recording ||
            (_whisper.IsModelAvailable && MicrophoneSelector.Items.Count > 0));
        UpdateHandsFreeButtonState();
    }

    private void UpdateHandsFreeButtonState()
    {
        HandsFreeButton.IsEnabled = _handsFreeEnabled || !_isBusy;
        HandsFreeButton.ToolTip = _handsFreeEnabled
            ? "Turn hands-free listening off"
            : "Listen automatically and send after a pause";
    }

    private void UpdateMicrophoneIcon(bool? isRecording = null, bool? isHovered = null)
    {
        var recording = isRecording ?? _microphoneCapture.IsRecording;
        var hovered = isHovered ?? StartRecordingButton.IsMouseOver;
        var isDarkMode = ThemeToggle.IsChecked == true;
        var color = recording
            ? Colors.Red
            : hovered
                ? isDarkMode ? Color.FromRgb(215, 215, 215) : Color.FromRgb(48, 48, 48)
                : isDarkMode ? Colors.White : Colors.Black;
        RecordingMicrophoneIcon.Fill = new SolidColorBrush(color);
    }

    private sealed record ConversationEntry(string Role, string Content, string SpeechText);
}