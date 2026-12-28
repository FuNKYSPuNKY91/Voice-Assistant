using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using VoiceAssistant.Models;
using VoiceAssistant.Services;

namespace VoiceAssistant;

public partial class MainWindow : Window
{
    private const int WakeWordActivationTimeoutSeconds = 8;
    private const int InitialAssistantProgressDelayMilliseconds = 4000;
    private const int StreamAssistantProgressDelayMilliseconds = 12000;
    private const int RepeatedAssistantProgressDelayMilliseconds = 15000;
    private const int SettingsTransitionDurationMilliseconds = 240;
    private readonly MicrophoneCaptureService _microphoneCapture = new();
    private readonly SileroVadService _sileroVad = new();
    private readonly VoiceTriggerDetectorService _voiceTriggerDetector = new();
    private readonly WindowsSpeechService _speech = new();
    private readonly PiperSpeechService _piperSpeech;
    private readonly WhisperSpeechService _whisper = new();
    private readonly VoiceStudioSpeechService _voiceStudio;
    private readonly OllamaChatClient _ollama = new();
    private readonly LmStudioChatClient _lmStudio = new();
    private readonly AgentToolService _agentTools = new();
    private readonly Dictionary<AgentKind, List<ChatMessage>> _agentConversations = [];
    private readonly Dictionary<AgentKind, ObservableCollection<ConversationEntry>> _agentEntries = [];
    private readonly ObservableCollection<double> _visualizerHeights = [];
    private readonly ObservableCollection<ChatFileAttachment> _attachments = [];
    private readonly ChatAttachmentService _attachmentService = new();
    private readonly VoiceActivityDetector _handsFreeActivityDetector = new();
    private readonly CancellationTokenSource _windowCancellation = new();
    private readonly AxisAngleRotation3D _ufoRotation = new(new Vector3D(0, 1, 0), 0);
    private readonly DispatcherTimer _visualizerTimer;
    private readonly DispatcherTimer _handsFreeTimer;
    private readonly DispatcherTimer _ufoSpinTimer;
    private readonly UserSettingsStore _settingsStore;
    private UserSettings _settings = new();
    private AgentProfile _activeAgent = AgentProfile.Default;
    private string? _workspaceDirectory;
    private CancellationTokenSource? _speechCancellation;
    private CancellationTokenSource? _voiceRefreshCancellation;
    private CancellationTokenSource? _sileroVadProcessingCancellation;
    private Channel<byte[]>? _sileroVadAudioQueue;
    private bool _isBusy;
    private bool _isRefreshingModels;
    private bool _isRefreshingVoices;
    private bool _isLoadingModel;
    private bool _isSpeaking;
    private bool _isSpeechChunkPlaying;
    private bool _handsFreeEnabled;
    private bool _messageInputVisible = true;
    private bool _handsFreeWakeWordActivated;
    private bool _isProcessingHandsFreeUtterance;
    private bool _workspaceModeEnabled = true;
    private bool _settingsExpanded = true;
    private int _settingsTransitionVersion;
    private DispatcherTimer? _settingsTransitionTimer;
    private int _handsFreeSpeechActivityDuringPlayback;
    private int _handsFreeAudioFailurePosted;
    private int _toolsUsedThisTurn;
    private string? _activeToolName;
    private float _speechActivity;
    private double _visualizerPhase;
    private DateTimeOffset _handsFreeWakeWordExpiresAt;

    public MainWindow()
        : this(new UserSettingsStore(), new PiperSpeechService(), new VoiceStudioSpeechService())
    {
    }

    public MainWindow(UserSettingsStore settingsStore)
        : this(settingsStore, new PiperSpeechService(), new VoiceStudioSpeechService())
    {
    }

    public MainWindow(UserSettingsStore settingsStore, PiperSpeechService piperSpeech)
        : this(settingsStore, piperSpeech, new VoiceStudioSpeechService())
    {
    }

    public MainWindow(
        UserSettingsStore settingsStore,
        PiperSpeechService piperSpeech,
        VoiceStudioSpeechService voiceStudio)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(piperSpeech);
        ArgumentNullException.ThrowIfNull(voiceStudio);
        _settingsStore = settingsStore;
        _piperSpeech = piperSpeech;
        _voiceStudio = voiceStudio;
        InitializeComponent();
        GpuOffloadSlider.ValueChanged += GpuOffloadSlider_ValueChanged;
        WakeWordSensitivitySlider.ValueChanged += WakeWordSensitivitySlider_ValueChanged;
        StopCommandSensitivitySlider.ValueChanged += StopCommandSensitivitySlider_ValueChanged;
        _settings = _settingsStore.Load();
        ModelProviderSelector.ItemsSource = new[] { OllamaChatClient.ProviderName, LmStudioChatClient.ProviderName };
        ModelProviderSelector.SelectedItem = string.Equals(_settings.ModelProvider, LmStudioChatClient.ProviderName,
            StringComparison.OrdinalIgnoreCase)
            ? LmStudioChatClient.ProviderName
            : OllamaChatClient.ProviderName;
        GpuOffloadSlider.Value = Math.Clamp(_settings.GpuOffloadLayers, -1, 128);
        WakeWordSensitivitySlider.Value = Math.Clamp(
            _settings.WakeWordSensitivity,
            WakeWordSensitivitySlider.Minimum,
            WakeWordSensitivitySlider.Maximum);
        StopCommandSensitivitySlider.Value = Math.Clamp(
            _settings.StopCommandSensitivity,
            StopCommandSensitivitySlider.Minimum,
            StopCommandSensitivitySlider.Maximum);
        WakeWordInput.Text = WakeWordMatcher.IsValidWakeWord(_settings.WakeWord)
            ? _settings.WakeWord.Trim()
            : UserSettings.DefaultWakeWord;
        foreach (var profile in AgentProfile.All)
        {
            _agentConversations.Add(profile.Kind, []);
            _agentEntries.Add(profile.Kind, []);
        }

        _activeAgent = AgentProfile.Default;
        _workspaceDirectory = GetAvailableWorkspaceDirectory(_settings.WorkspaceDirectory);
        _workspaceModeEnabled = _settings.WorkspaceModeEnabled;
        WorkspaceModeToggle.IsChecked = _workspaceModeEnabled;
        WorkspaceText.Text = _workspaceDirectory ?? "No workspace folder selected";
        WorkspaceText.ToolTip = WorkspaceText.Text;
        InitializeUfo();
        ConversationItems.ItemsSource = _agentEntries[_activeAgent.Kind];
        AttachmentItems.ItemsSource = _attachments;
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
        _voiceStudio.SpeechProgress += Speech_SpeechProgress;
        _microphoneCapture.InputLevelChanged += MicrophoneCapture_InputLevelChanged;
        RefreshMicrophones();
        var speechEngines = new[]
        {
            WindowsSpeechService.EngineName,
            PiperSpeechService.EngineName,
            VoiceStudioSpeechService.EngineName
        };
        SpeechEngineSelector.ItemsSource = speechEngines;
        SpeechEngineSelector.SelectedItem = speechEngines.FirstOrDefault(engine =>
            engine.Equals(_settings.SpeechEngine, StringComparison.OrdinalIgnoreCase)) ?? WindowsSpeechService.EngineName;
        RefreshVoices();
        ThemeToggle.IsChecked = _settings.IsDarkMode;
        ApplyTheme(_settings.IsDarkMode);
        UpdateProviderControls();
        UpdateModelControls();
        UpdateRecordingButtonState();
        UpdateHandsFreeButtonState();
        UpdateWorkspaceControls();
        Loaded += MainWindow_Loaded;
    }

    protected override void OnClosed(EventArgs e)
    {
        SaveSettings();
        _speechCancellation?.Cancel();
        _voiceRefreshCancellation?.Cancel();
        _visualizerTimer.Stop();
        _handsFreeTimer.Stop();
        _ufoSpinTimer.Stop();
        _speech.SpeechProgress -= Speech_SpeechProgress;
        _piperSpeech.SpeechProgress -= Speech_SpeechProgress;
        _voiceStudio.SpeechProgress -= Speech_SpeechProgress;
        _microphoneCapture.InputLevelChanged -= MicrophoneCapture_InputLevelChanged;
        _microphoneCapture.SelectedChannelAudioAvailable -= MicrophoneCapture_SelectedChannelAudioAvailable;
        StopSileroVadProcessing();
        _windowCancellation.Cancel();
        _windowCancellation.Dispose();
        _microphoneCapture.Dispose();
        _sileroVad.Dispose();
        _voiceTriggerDetector.Dispose();
        _ollama.Dispose();
        _lmStudio.Dispose();
        _voiceStudio.Dispose();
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
        await EnsureSileroVadModelAsync();
        await EnsureWhisperModelAsync();
    }

    private async void RefreshModels_Click(object sender, RoutedEventArgs e) => await RefreshModelsAsync();

    private async void ModelProviderSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || ModelProviderSelector.SelectedItem is not string provider)
        {
            return;
        }

        _settings.ModelProvider = provider;
        ModelSelector.ItemsSource = Array.Empty<string>();
        ModelLoadProgressBar.Visibility = Visibility.Collapsed;
        ModelLoadStatusText.Visibility = Visibility.Collapsed;
        UpdateProviderControls();
        await RefreshModelsAsync();
    }

    private async void LoadModel_Click(object sender, RoutedEventArgs e) => await LoadSelectedModelAsync();

    private async Task LoadSelectedModelAsync()
    {
        if (_isLoadingModel || _isBusy || _microphoneCapture.IsRecording)
        {
            return;
        }

        if (IsLmStudioSelected)
        {
            StatusText.Text = "Load models in LM Studio, then choose Refresh models.";
            return;
        }

        if (ModelSelector.SelectedItem is not string model)
        {
            StatusText.Text = "Select an installed Ollama model before loading it.";
            return;
        }

        _isLoadingModel = true;
        ModelLoadProgressBar.Value = 0;
        ModelLoadProgressBar.IsIndeterminate = true;
        ModelLoadProgressBar.Visibility = Visibility.Visible;
        ModelLoadStatusText.Text = $"Loading {model}…";
        ModelLoadStatusText.Visibility = Visibility.Visible;
        SetBusyState(true);
        StatusText.Text = $"Loading {model} into Ollama…";

        try
        {
            await _ollama.LoadModelAsync(model, _windowCancellation.Token, GetSelectedGpuOffloadLayers());
            if (_windowCancellation.IsCancellationRequested)
            {
                return;
            }

            ModelLoadProgressBar.IsIndeterminate = false;
            ModelLoadProgressBar.Value = 100;
            ModelLoadStatusText.Text = $"{model} is loaded and will stay warm for 5 minutes.";
            StatusText.Text = $"{model} is loaded and ready.";
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ModelLoadProgressBar.IsIndeterminate = false;
            ModelLoadProgressBar.Visibility = Visibility.Collapsed;
            ModelLoadStatusText.Text = $"Couldn't load {model}: {exception.Message}";
            StatusText.Text = ModelLoadStatusText.Text;
        }
        finally
        {
            _isLoadingModel = false;
            if (!_windowCancellation.IsCancellationRequested)
            {
                SetBusyState(false);
            }
        }
    }

    private void ModelSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingModel)
        {
            return;
        }

        if (ModelSelector.SelectedItem is string model)
        {
            if (IsLmStudioSelected)
            {
                _settings.LmStudioModel = model;
            }
            else
            {
                _settings.OllamaModel = model;
            }
        }

        ModelLoadProgressBar.Visibility = Visibility.Collapsed;
        ModelLoadStatusText.Visibility = Visibility.Collapsed;
        UpdateModelControls();
    }

    private void GpuOffloadSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var layers = (int)Math.Round(GpuOffloadSlider.Value);
        GpuOffloadValueText.Text = layers switch
        {
            -1 => "Auto",
            0 => "CPU only",
            _ => $"{layers} layers"
        };
    }

    private void WakeWordSensitivitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        WakeWordSensitivityValueText.Text = $"{e.NewValue:0.00} (lower = more sensitive)";
    }

    private void StopCommandSensitivitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        StopCommandSensitivityValueText.Text = $"{e.NewValue:0.00} (lower = more sensitive)";
    }

    private int? GetSelectedGpuOffloadLayers()
    {
        var layers = (int)Math.Round(GpuOffloadSlider.Value);
        return layers < 0 ? null : layers;
    }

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
            var isLmStudio = IsLmStudioSelected;
            var provider = SelectedModelProvider;
            var preferredModel = isLmStudio ? _settings.LmStudioModel : _settings.OllamaModel;
            var models = isLmStudio
                ? await _lmStudio.GetInstalledModelsAsync(_windowCancellation.Token)
                : await _ollama.GetInstalledModelsAsync(_windowCancellation.Token);
            if (_windowCancellation.IsCancellationRequested)
            {
                return;
            }

            ModelSelector.ItemsSource = models;
            ModelSelector.SelectedItem = models.FirstOrDefault(model =>
                                                 model.Equals(preferredModel, StringComparison.OrdinalIgnoreCase))
                                             ?? (!isLmStudio
                                                 ? models.FirstOrDefault(model => model.Equals(
                                                     _ollama.Model, StringComparison.OrdinalIgnoreCase))
                                                 : null)
                                             ?? models.FirstOrDefault();

            StatusText.Text = models.Count == 0
                ? isLmStudio
                    ? "No LM Studio models are loaded. Start its local server and load a model, then choose Refresh models."
                    : "No Ollama models are installed. Run 'ollama pull qwen3:8b', then choose Refresh models."
                : $"Found {models.Count} {provider} model(s). Selected {ModelSelector.SelectedItem}.";
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't list {SelectedModelProvider} models: {exception.Message} " +
                              $"Make sure {SelectedModelProvider} is running, then choose Refresh models to retry.";
        }
        finally
        {
            _isRefreshingModels = false;
            UpdateModelControls();
        }
    }

    private void UpdateModelControls(bool? isRecording = null)
    {
        var canChangeModel = !_isBusy && !(isRecording ?? _microphoneCapture.IsRecording) &&
                             !_isRefreshingModels && !_isLoadingModel;
        ModelProviderSelector.IsEnabled = canChangeModel;
        ModelSelector.IsEnabled = canChangeModel && ModelSelector.Items.Count > 0;
        RefreshModelsButton.IsEnabled = canChangeModel;
        LoadModelButton.IsEnabled = canChangeModel && !IsLmStudioSelected && ModelSelector.SelectedItem is string;
        GpuOffloadSlider.IsEnabled = canChangeModel && !IsLmStudioSelected;
    }

    private void UpdateProviderControls()
    {
        var isLmStudio = IsLmStudioSelected;
        ModelLabel.Text = $"{SelectedModelProvider} model";
        ModelLoadPanel.Visibility = isLmStudio ? Visibility.Collapsed : Visibility.Visible;
        GpuOffloadPanel.Visibility = isLmStudio ? Visibility.Collapsed : Visibility.Visible;
        UpdateModelControls();
    }

    private bool IsLmStudioSelected =>
        ModelProviderSelector.SelectedItem as string == LmStudioChatClient.ProviderName;

    private string SelectedModelProvider => IsLmStudioSelected
        ? LmStudioChatClient.ProviderName
        : OllamaChatClient.ProviderName;

    private void WorkspaceMode_Changed(object sender, RoutedEventArgs e)
    {
        _workspaceModeEnabled = WorkspaceModeToggle.IsChecked == true;
        StatusText.Text = _workspaceModeEnabled
            ? _workspaceDirectory is null
                ? "Workspace mode is on, but no folder is selected. Choose a folder before using file tools."
                : $"Workspace mode is on. File tools are restricted to {_workspaceDirectory}."
            : "Workspace mode is off. File tools can use paths accessible to your account.";
    }

    private void SettingsToggle_Click(object sender, RoutedEventArgs e)
    {
        var isExpanded = !_settingsExpanded;
        _settingsExpanded = isExpanded;
        var transitionVersion = ++_settingsTransitionVersion;
        var transform = (TranslateTransform)SettingsPanel.RenderTransform;
        var wasCollapsed = SettingsPanel.Visibility == Visibility.Collapsed;
        var startingOpacity = wasCollapsed ? 0 : SettingsPanel.Opacity;
        var startingOffset = wasCollapsed ? -10 : transform.Y;

        if (isExpanded)
        {
            SettingsPanel.Visibility = Visibility.Visible;
            SettingsPanel.IsHitTestVisible = true;
        }
        else
        {
            SettingsPanel.IsHitTestVisible = false;
            if (SettingsPanel.IsKeyboardFocusWithin)
            {
                SettingsToggleButton.Focus();
            }
        }

        var duration = new Duration(TimeSpan.FromMilliseconds(SettingsTransitionDurationMilliseconds));
        var opacityAnimation = new DoubleAnimation(startingOpacity, isExpanded ? 1 : 0, duration)
        {
            EasingFunction = new CubicEase { EasingMode = isExpanded ? EasingMode.EaseOut : EasingMode.EaseIn }
        };
        _settingsTransitionTimer?.Stop();
        var transitionTimer = new DispatcherTimer { Interval = duration.TimeSpan };
        _settingsTransitionTimer = transitionTimer;
        transitionTimer.Tick += (_, _) =>
        {
            transitionTimer.Stop();
            if (transitionVersion != _settingsTransitionVersion)
            {
                return;
            }

            if (!isExpanded)
            {
                SettingsPanel.Visibility = Visibility.Collapsed;
            }

            SettingsPanel.Opacity = 1;
            SettingsPanel.BeginAnimation(UIElement.OpacityProperty, null);
            transform.Y = 0;
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            _settingsTransitionTimer = null;
        };
        transitionTimer.Start();
        SettingsPanel.BeginAnimation(UIElement.OpacityProperty, opacityAnimation, HandoffBehavior.SnapshotAndReplace);
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(startingOffset, isExpanded ? 0 : -10, duration)
            {
                EasingFunction = new CubicEase { EasingMode = isExpanded ? EasingMode.EaseOut : EasingMode.EaseIn }
            }, HandoffBehavior.SnapshotAndReplace);

        SettingsExpandArrow.Data = Geometry.Parse(isExpanded
            ? "M 0,0 L 10,0 L 5,6 Z"
            : "M 0,0 L 6,5 L 0,10 Z");
        var action = isExpanded ? "Collapse" : "Expand";
        SettingsToggleButton.ToolTip = $"{action} settings";
        AutomationProperties.SetName(SettingsToggleButton, $"{action} settings");
    }

    private void ChooseWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _microphoneCapture.IsRecording)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose the folder allowed in workspace mode",
            Multiselect = false
        };
        if (!string.IsNullOrWhiteSpace(_workspaceDirectory))
        {
            dialog.FolderName = _workspaceDirectory;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _workspaceDirectory = Path.GetFullPath(dialog.FolderName);
            WorkspaceText.Text = _workspaceDirectory;
            WorkspaceText.ToolTip = _workspaceDirectory;
            UpdateWorkspaceControls();
            StatusText.Text = _workspaceModeEnabled
                ? $"Workspace selected. File tools are restricted to {_workspaceDirectory}."
                : "Workspace folder saved. Turn on workspace mode to restrict file tools to it.";
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't use that workspace folder: {exception.Message}";
        }
    }

    private void OpenWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var directory = GetAvailableWorkspaceDirectory(_workspaceDirectory);
        if (directory is null)
        {
            StatusText.Text = "Choose an existing workspace folder first.";
            UpdateWorkspaceControls();
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory)
            {
                UseShellExecute = true
            });
            StatusText.Text = $"Opened workspace folder: {directory}";
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't open the workspace folder: {exception.Message}";
        }
    }

    private void UpdateWorkspaceControls(bool? isRecording = null)
    {
        var canChangeWorkspaceMode = !_isBusy && !(isRecording ?? _microphoneCapture.IsRecording);
        WorkspaceModeToggle.IsEnabled = canChangeWorkspaceMode;
        ChooseWorkspaceButton.IsEnabled = canChangeWorkspaceMode;
        OpenWorkspaceButton.IsEnabled = canChangeWorkspaceMode &&
                                        GetAvailableWorkspaceDirectory(_workspaceDirectory) is not null;
    }

    private static string? GetAvailableWorkspaceDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        try
        {
            return Directory.Exists(directory) ? Path.GetFullPath(directory) : null;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private void RefreshVoices()
    {
        var usePiper = IsPiperEngineSelected;
        var useVoiceStudio = IsVoiceStudioEngineSelected;
        VoiceLabel.Text = usePiper ? "Piper voice" : useVoiceStudio ? "VoiceStudio voice" : "Microsoft voice";
        OpenPiperVoicesFolderButton.Visibility = usePiper ? Visibility.Visible : Visibility.Collapsed;
        if (useVoiceStudio)
        {
            VoiceSelector.DisplayMemberPath = nameof(VoiceStudioVoice.Name);
            VoiceSelector.ItemsSource = Array.Empty<VoiceStudioVoice>();
            VoiceSelector.SelectedItem = null;
            _ = RefreshVoiceStudioVoicesAsync();
            return;
        }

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
                    StatusText.Text = "Piper runtime not found. Rebuild or publish the app to include its bundled runtime.";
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

    private bool IsVoiceStudioEngineSelected =>
        SpeechEngineSelector.SelectedItem as string == VoiceStudioSpeechService.EngineName;

    private async void SpeechEngineSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SpeechEngineSelector.SelectedItem is string engine)
        {
            _settings.SpeechEngine = engine;
            RefreshVoices();
            if (IsLoaded && !IsVoiceStudioEngineSelected)
            {
                await EnsureWhisperModelAsync();
            }
        }
    }

    private void VoiceSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VoiceSelector.SelectedItem is null)
        {
            return;
        }

        if (IsPiperEngineSelected)
        {
            _settings.PiperVoice = (VoiceSelector.SelectedItem as PiperVoiceModel)?.Name;
        }
        else if (IsVoiceStudioEngineSelected)
        {
            _settings.VoiceStudioVoiceId = (VoiceSelector.SelectedItem as VoiceStudioVoice)?.Id;
        }
        else
        {
            _settings.SpeechVoice = VoiceSelector.SelectedItem as string;
        }
    }

    private async Task RefreshVoiceStudioVoicesAsync()
    {
        _voiceRefreshCancellation?.Cancel();
        var refreshCancellation = CancellationTokenSource.CreateLinkedTokenSource(_windowCancellation.Token);
        _voiceRefreshCancellation = refreshCancellation;
        _isRefreshingVoices = true;
        UpdateVoiceControls();
        StatusText.Text = "Connecting to VoiceStudio to list voices…";
        try
        {
            var voices = await _voiceStudio.GetInstalledVoicesAsync(refreshCancellation.Token);
            if (refreshCancellation.IsCancellationRequested || !IsVoiceStudioEngineSelected)
            {
                return;
            }

            VoiceSelector.ItemsSource = voices;
            VoiceSelector.SelectedItem = voices.FirstOrDefault(voice =>
                voice.Id.Equals(_settings.VoiceStudioVoiceId, StringComparison.OrdinalIgnoreCase))
                ?? voices.FirstOrDefault();
            StatusText.Text = voices.Count == 0
                ? "VoiceStudio is running, but it has no available voices. Select or install a voice in VoiceStudio, then refresh."
                : "VoiceStudio voices are ready. Speech input and output will use its local service.";
        }
        catch (OperationCanceledException) when (refreshCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!refreshCancellation.IsCancellationRequested && IsVoiceStudioEngineSelected)
            {
                VoiceSelector.ItemsSource = Array.Empty<VoiceStudioVoice>();
                StatusText.Text = $"Couldn't list VoiceStudio voices: {exception.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_voiceRefreshCancellation, refreshCancellation))
            {
                _voiceRefreshCancellation = null;
                _isRefreshingVoices = false;
                UpdateVoiceControls();
            }

            refreshCancellation.Dispose();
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

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeRestoreWindow_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateCaptionButtons();
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_StateChanged(object? sender, EventArgs e) => UpdateCaptionButtons();

    private void UpdateCaptionButtons()
    {
        var isMaximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Visibility = isMaximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreGlyph.Visibility = isMaximized ? Visibility.Visible : Visibility.Collapsed;
        MaximizeRestoreWindowButton.ToolTip = isMaximized ? "Restore" : "Maximize";
        AutomationProperties.SetName(MaximizeRestoreWindowButton, isMaximized ? "Restore window" : "Maximize window");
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
                ModelProvider = SelectedModelProvider,
                OllamaModel = IsLmStudioSelected
                    ? _settings.OllamaModel
                    : ModelSelector.SelectedItem as string ?? _settings.OllamaModel,
                LmStudioModel = IsLmStudioSelected
                    ? ModelSelector.SelectedItem as string ?? _settings.LmStudioModel
                    : _settings.LmStudioModel,
                GpuOffloadLayers = (int)Math.Round(GpuOffloadSlider.Value),
                SpeechVoice = IsPiperEngineSelected || IsVoiceStudioEngineSelected
                    ? _settings.SpeechVoice
                    : VoiceSelector.SelectedItem as string,
                SpeechEngine = SpeechEngineSelector.SelectedItem as string,
                PiperVoice = IsPiperEngineSelected
                    ? (VoiceSelector.SelectedItem as PiperVoiceModel)?.Name
                    : _settings.PiperVoice,
                VoiceStudioVoiceId = IsVoiceStudioEngineSelected
                    ? (VoiceSelector.SelectedItem as VoiceStudioVoice)?.Id
                    : _settings.VoiceStudioVoiceId,
                WorkspaceDirectory = _workspaceDirectory,
                WorkspaceModeEnabled = _workspaceModeEnabled,
                WakeWord = WakeWordInput.Text.Trim(),
                WakeWordSensitivity = WakeWordSensitivitySlider.Value,
                StopCommandSensitivity = StopCommandSensitivitySlider.Value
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
        ChannelSelector.IsEnabled = microphone is { ChannelCount: > 1 };
    }

    private void MicrophoneCapture_InputLevelChanged(float level)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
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

    private void MicrophoneCapture_SelectedChannelAudioAvailable(byte[] audio)
    {
        var audioQueue = _sileroVadAudioQueue;
        if (!_handsFreeEnabled || !_microphoneCapture.IsRecording || !_sileroVad.IsReady ||
            !_voiceTriggerDetector.IsReady || audioQueue is null)
        {
            return;
        }

        if (!audioQueue.Writer.TryWrite(audio))
        {
            ReportHandsFreeAudioProcessingFailure(new InvalidOperationException(
                "Hands-free audio processing could not keep up with microphone capture; listening was stopped to avoid losing speech."));
        }
    }

    private void StartSileroVadProcessing()
    {
        StopSileroVadProcessing();
        var audioQueue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_windowCancellation.Token);
        _sileroVadAudioQueue = audioQueue;
        _sileroVadProcessingCancellation = cancellation;
        _microphoneCapture.SelectedChannelAudioAvailable += MicrophoneCapture_SelectedChannelAudioAvailable;
        _ = Task.Run(() => ProcessSileroVadAudioAsync(audioQueue.Reader, cancellation.Token));
    }

    private void StopSileroVadProcessing()
    {
        var audioQueue = _sileroVadAudioQueue;
        _sileroVadAudioQueue = null;
        _microphoneCapture.SelectedChannelAudioAvailable -= MicrophoneCapture_SelectedChannelAudioAvailable;
        audioQueue?.Writer.TryComplete();
        var cancellation = _sileroVadProcessingCancellation;
        _sileroVadProcessingCancellation = null;
        if (cancellation is not null)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }

        _sileroVad.ResetStream();
        _voiceTriggerDetector.ResetStream();
    }

    private void EnsureHandsFreeAudioProcessingStarted()
    {
        if (_handsFreeEnabled && _sileroVadAudioQueue is null)
        {
            StartSileroVadProcessing();
        }
    }

    private async Task ProcessSileroVadAudioAsync(ChannelReader<byte[]> audioReader, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var audio in audioReader.ReadAllAsync(cancellationToken))
            {
                if (!_handsFreeEnabled || !_microphoneCapture.IsRecording)
                {
                    continue;
                }

                var observedAt = DateTimeOffset.UtcNow;
                foreach (var trigger in _voiceTriggerDetector.ProcessPcm16(audio))
                {
                    if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    {
                        _ = Dispatcher.BeginInvoke(new Action(() => HandleVoiceTrigger(trigger)));
                    }
                }

                foreach (var probability in _sileroVad.ProcessPcm16(audio))
                {
                    if (_handsFreeActivityDetector.ObserveSpeechProbability(probability, observedAt) && _isSpeaking)
                    {
                        Interlocked.Exchange(ref _handsFreeSpeechActivityDuringPlayback, 1);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ReportHandsFreeAudioProcessingFailure(exception);
        }
    }

    private void HandleVoiceTrigger(VoiceTrigger trigger)
    {
        if (!_handsFreeEnabled || !_microphoneCapture.IsRecording)
        {
            return;
        }

        if (trigger == VoiceTrigger.StopTalking)
        {
            _handsFreeWakeWordActivated = false;
            _handsFreeWakeWordExpiresAt = default;
            if (_isSpeaking && _speechCancellation is not null)
            {
                StatusText.Text = "Stop command detected. Stopping the spoken reply…";
                _speechCancellation.Cancel();
            }
            else if (!_isBusy)
            {
                StatusText.Text = GetHandsFreeListeningStatus();
            }

            return;
        }

        ListeningEarconService.PlayWakeWordDetected();
        _handsFreeWakeWordActivated = true;
        _handsFreeWakeWordExpiresAt = DateTimeOffset.UtcNow.AddSeconds(WakeWordActivationTimeoutSeconds);
        if (_isSpeaking)
        {
            StatusText.Text = "Wake word detected. Stopping the reply and listening…";
            _speechCancellation?.Cancel();
        }
        else if (!_isBusy)
        {
            StatusText.Text = GetHandsFreeListeningStatus();
        }
    }

    private void ReportHandsFreeAudioProcessingFailure(Exception exception)
    {
        if (Interlocked.Exchange(ref _handsFreeAudioFailurePosted, 1) != 0)
        {
            return;
        }

        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            Interlocked.Exchange(ref _handsFreeAudioFailurePosted, 0);
            return;
        }

        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (!_handsFreeEnabled)
                {
                    return;
                }

                _handsFreeEnabled = false;
                HandsFreeButton.IsChecked = false;
                _handsFreeTimer.Stop();
                _handsFreeActivityDetector.Reset();
                StopSileroVadProcessing();
                UpdateHandsFreeButtonState();
                StatusText.Text = $"Hands-free audio processing failed and listening was stopped: {exception.Message}";
                _ = StopHandsFreeCaptureAsync();
            }
            finally
            {
                Interlocked.Exchange(ref _handsFreeAudioFailurePosted, 0);
            }
        }));
    }

    private async void HandsFreeTimer_Tick(object? sender, EventArgs e)
    {
        if (!_handsFreeEnabled || !_microphoneCapture.IsRecording ||
            (_isBusy && !_isSpeaking) || _isProcessingHandsFreeUtterance)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (_handsFreeWakeWordActivated && !_handsFreeActivityDetector.HasPotentialSpeech &&
            now >= _handsFreeWakeWordExpiresAt)
        {
            _handsFreeWakeWordActivated = false;
            StatusText.Text = GetHandsFreeListeningStatus();
        }

        if (!_handsFreeActivityDetector.HasBeenSilentFor(now, TimeSpan.FromMilliseconds(800)))
        {
            if (!_handsFreeActivityDetector.HasPotentialSpeech)
            {
                _microphoneCapture.RetainRecentRecordingAudio(TimeSpan.FromMilliseconds(500));
            }

            return;
        }

        _handsFreeActivityDetector.Reset();
        if (!_handsFreeWakeWordActivated)
        {
            if (_isSpeaking)
            {
                await CheckStopCommandDuringPlaybackAsync();
            }
            else
            {
                _microphoneCapture.RetainRecentRecordingAudio(TimeSpan.FromMilliseconds(500));
            }

            return;
        }

        StatusText.Text = $"Wake word detected. Transcribing with {GetSelectedSpeechEngineName()}…";
        await ProcessHandsFreeUtteranceAsync();
    }

    private async Task CheckStopCommandDuringPlaybackAsync()
    {
        _isProcessingHandsFreeUtterance = true;
        try
        {
            StatusText.Text = "Checking for a stop command…";
            var audio = _microphoneCapture.CaptureRecordingSegment();
            var recognizedText = await TranscribeAudioAsync(audio, _windowCancellation.Token);
            if (WakeWordMatcher.IsStopPlaybackCommand(recognizedText, WakeWordInput.Text))
            {
                _handsFreeWakeWordActivated = false;
                _speechCancellation?.Cancel();
                StatusText.Text = "Stop command recognized. Stopping the spoken reply…";
            }
            else if (_isSpeaking)
            {
                StatusText.Text = "Reply is speaking. Say ‘stop talking’ or ‘stop speaking’ to interrupt.";
            }
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!_windowCancellation.IsCancellationRequested && _isSpeaking)
            {
                StatusText.Text = $"Couldn't check the stop command: {exception.Message}";
            }
        }
        finally
        {
            _isProcessingHandsFreeUtterance = false;
        }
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
        if (IsVoiceStudioEngineSelected)
        {
            UpdateRecordingButtonState();
            return;
        }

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

    private async Task EnsureSileroVadModelAsync()
    {
        if (_sileroVad.IsReady)
        {
            return;
        }

        StatusText.Text = File.Exists(_sileroVad.ModelPath)
            ? "Preparing the local Silero VAD model…"
            : $"Downloading Silero VAD {SileroVadService.ModelVersion}…";
        try
        {
            await _sileroVad.EnsureModelReadyAsync(_windowCancellation.Token);
            if (!_windowCancellation.IsCancellationRequested)
            {
                StatusText.Text = "Silero VAD is ready for hands-free listening.";
            }
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't prepare Silero VAD: {exception.Message} Hands-free mode is unavailable until it can be downloaded.";
        }
    }

    private async Task EnsureVoiceTriggerDetectorAsync(
        string wakeWord,
        float wakeWordThreshold,
        float stopCommandThreshold)
    {
        if (_voiceTriggerDetector.IsReadyForWakeWord(wakeWord, wakeWordThreshold, stopCommandThreshold))
        {
            return;
        }

        StatusText.Text = Directory.Exists(_voiceTriggerDetector.ModelDirectory)
            ? "Preparing the local voice trigger detector…"
            : $"Downloading the English voice trigger detector {VoiceTriggerDetectorService.ModelVersion}…";
        try
        {
            await _voiceTriggerDetector.EnsureReadyAsync(
                wakeWord,
                _windowCancellation.Token,
                wakeWordThreshold,
                stopCommandThreshold);
            if (!_windowCancellation.IsCancellationRequested)
            {
                StatusText.Text = "Local voice trigger detector is ready for hands-free listening.";
            }
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't prepare the local voice trigger detector: {exception.Message} Hands-free mode is unavailable until it can be prepared.";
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
            await StopRecordingAsync(requireWakeWord: _handsFreeEnabled);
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
            PlayListeningEarcon(isListening: false);
            _handsFreeWakeWordActivated = false;
            _handsFreeTimer.Stop();
            _handsFreeActivityDetector.Reset();
            StopSileroVadProcessing();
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

        if (!WakeWordMatcher.IsValidWakeWord(WakeWordInput.Text))
        {
            HandsFreeButton.IsChecked = false;
            StatusText.Text = "Enter a wake word before enabling hands-free mode.";
            UpdateHandsFreeButtonState();
            return;
        }

        if (!_sileroVad.IsReady)
        {
            HandsFreeButton.IsChecked = false;
            SetBusyState(true);
            try
            {
                await EnsureSileroVadModelAsync();
            }
            finally
            {
                SetBusyState(false);
            }

            if (!_sileroVad.IsReady || _windowCancellation.IsCancellationRequested)
            {
                return;
            }

            HandsFreeButton.IsChecked = true;
        }

        var wakeWordThreshold = (float)WakeWordSensitivitySlider.Value;
        var stopCommandThreshold = (float)StopCommandSensitivitySlider.Value;
        if (!_voiceTriggerDetector.IsReadyForWakeWord(WakeWordInput.Text, wakeWordThreshold, stopCommandThreshold))
        {
            HandsFreeButton.IsChecked = false;
            SetBusyState(true);
            try
            {
                await EnsureVoiceTriggerDetectorAsync(WakeWordInput.Text, wakeWordThreshold, stopCommandThreshold);
            }
            finally
            {
                SetBusyState(false);
            }

            if (!_voiceTriggerDetector.IsReadyForWakeWord(WakeWordInput.Text, wakeWordThreshold, stopCommandThreshold) ||
                _windowCancellation.IsCancellationRequested)
            {
                return;
            }

            HandsFreeButton.IsChecked = true;
        }

        if (_isBusy && !_handsFreeEnabled)
        {
            HandsFreeButton.IsChecked = false;
            return;
        }

        _handsFreeEnabled = true;
        _handsFreeWakeWordActivated = false;
        _handsFreeActivityDetector.Reset();
        StartSileroVadProcessing();
        if (!_microphoneCapture.IsRecording && !TryStartMicrophoneCapture())
        {
            _handsFreeEnabled = false;
            HandsFreeButton.IsChecked = false;
            StopSileroVadProcessing();
            UpdateHandsFreeButtonState();
            return;
        }

        _handsFreeTimer.Start();
        PlayListeningEarcon(isListening: true);
        StatusText.Text = GetHandsFreeListeningStatus();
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

        if (!IsVoiceStudioEngineSelected && !_whisper.IsModelAvailable)
        {
            StatusText.Text = "The Whisper model is downloading or unavailable. Check the download status and restart the app to retry.";
            return false;
        }

        try
        {
            _sileroVad.ResetStream();
            _voiceTriggerDetector.ResetStream();
            _handsFreeActivityDetector.Reset();
            _microphoneCapture.StartRecording(microphone.DeviceNumber, channel.ChannelNumber);
            EnsureHandsFreeAudioProcessingStarted();
            SetRecordingState(true);
            if (!_handsFreeEnabled)
            {
                PlayListeningEarcon(isListening: true);
            }

            VisualizerStatusText.Text = "MICROPHONE";
            StatusText.Text = _handsFreeEnabled
                ? GetHandsFreeListeningStatus()
                : $"Listening on {microphone.Name}, input {channel.ChannelNumber}.";
            return true;
        }
        catch (Exception exception)
        {
            ResetVisualizer();
            StatusText.Text = $"Couldn't start microphone recording: {exception.Message}";
            return false;
        }
    }

    private static void PlayListeningEarcon(bool isListening)
    {
        ListeningEarconService.Play(isListening);
    }

    private async Task StopRecordingAsync(bool requireWakeWord = false)
    {
        SetBusyState(true);
        try
        {
            var audio = await _microphoneCapture.StopRecordingAsync();
            if (!requireWakeWord)
            {
                PlayListeningEarcon(isListening: false);
            }

            SetRecordingState(false);
            ResetVisualizer();
            StatusText.Text = $"Transcribing with {GetSelectedSpeechEngineName()}…";
            var recognizedText = await TranscribeAudioAsync(audio, _windowCancellation.Token);
            if (requireWakeWord)
            {
                if (_handsFreeWakeWordActivated)
                {
                    _handsFreeWakeWordActivated = false;
                    await SendMessageAsync(recognizedText);
                }
                else if (WakeWordMatcher.TryExtractCommand(recognizedText, WakeWordInput.Text, out var command))
                {
                    if (string.IsNullOrWhiteSpace(command))
                    {
                        _handsFreeWakeWordActivated = true;
                        _handsFreeWakeWordExpiresAt = DateTimeOffset.UtcNow
                            .AddSeconds(WakeWordActivationTimeoutSeconds);
                    }
                    else
                    {
                        await SendMessageAsync(command);
                    }
                }
                else
                {
                    StatusText.Text = $"Wake word not heard. Say ‘{WakeWordInput.Text.Trim()}’ to activate.";
                }
            }
            else
            {
                MessageInput.Text = recognizedText;
                await SendMessageAsync(recognizedText);
            }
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

    private async Task ProcessHandsFreeUtteranceAsync()
    {
        _isProcessingHandsFreeUtterance = true;
        var wasBusy = _isBusy;
        if (!wasBusy)
        {
            SetBusyState(true);
        }

        var shouldRestoreListeningStatus = false;
        try
        {
            var audio = _microphoneCapture.CaptureRecordingSegment();
            var recognizedText = await TranscribeAudioAsync(audio, _windowCancellation.Token);
            _isProcessingHandsFreeUtterance = false;

            if (_handsFreeWakeWordActivated)
            {
                _handsFreeWakeWordActivated = false;
                var hasWakeWordPrefix = WakeWordMatcher.TryExtractCommand(recognizedText, WakeWordInput.Text, out var command);
                if (hasWakeWordPrefix && string.IsNullOrWhiteSpace(command))
                {
                    var now = DateTimeOffset.UtcNow;
                    _handsFreeWakeWordActivated = true;
                    _handsFreeWakeWordExpiresAt = now.AddSeconds(WakeWordActivationTimeoutSeconds);
                    shouldRestoreListeningStatus = true;
                }
                else
                {
                    var request = hasWakeWordPrefix ? command : recognizedText.Trim();
                    if (request.Length > 0)
                    {
                        MessageInput.Text = request;
                        await SendMessageAsync(request);
                    }

                    shouldRestoreListeningStatus = true;
                }
            }
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't transcribe hands-free speech: {exception.Message}";
        }
        finally
        {
            if (!wasBusy)
            {
                SetBusyState(false);
            }

            _isProcessingHandsFreeUtterance = false;
            if (shouldRestoreListeningStatus && _handsFreeEnabled && !_windowCancellation.IsCancellationRequested &&
                _microphoneCapture.IsRecording)
            {
                StatusText.Text = GetHandsFreeListeningStatus();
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
            StopSileroVadProcessing();
            SetRecordingState(false);
            _handsFreeActivityDetector.Reset();
        }
    }

    private void AddAttachments_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Supported files|*.txt;*.md;*.markdown;*.csv;*.tsv;*.json;*.jsonl;*.xml;*.yaml;*.yml;*.log;*.ini;*.toml;*.cs;*.xaml;*.sln;*.slnx;*.csproj;*.js;*.ts;*.py;*.java;*.kt;*.go;*.rs;*.c;*.h;*.cpp;*.html;*.css;*.sql;*.png;*.jpg;*.jpeg;*.webp|Images|*.png;*.jpg;*.jpeg;*.webp|All files|*.*"
        };
        if (dialog.ShowDialog(this) == true)
        {
            AddAttachments(dialog.FileNames);
        }
    }

    private void FileDrop_DragOver(object sender, DragEventArgs e)
    {
        var canAcceptFiles = e.Data.GetDataPresent(DataFormats.FileDrop) && !_isBusy &&
                             !_microphoneCapture.IsRecording;
        e.Effects = canAcceptFiles ? DragDropEffects.Copy : DragDropEffects.None;
        FileDropOverlay.Visibility = canAcceptFiles ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void FileDrop_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            var position = e.GetPosition(element);
            if (position.X < 0 || position.Y < 0 || position.X > element.ActualWidth ||
                position.Y > element.ActualHeight)
            {
                FileDropOverlay.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void FileDrop_Drop(object sender, DragEventArgs e)
    {
        FileDropOverlay.Visibility = Visibility.Collapsed;
        if (_isBusy || _microphoneCapture.IsRecording || !e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Copy;
        AddAttachments(paths);
        e.Handled = true;
    }

    private void AddAttachments(IEnumerable<string> paths)
    {
        try
        {
            var added = _attachmentService.ReadFiles(paths, _attachments);
            foreach (var attachment in added)
            {
                _attachments.Add(attachment);
            }

            AttachmentItems.Visibility = _attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = added.Count == 0
                ? "Those files are already attached."
                : $"Attached {added.Count} file{(added.Count == 1 ? string.Empty : "s")}. Ask a question or send to have the model analyze them.";
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't attach file: {exception.Message}";
        }
    }

    private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ChatFileAttachment attachment })
        {
            _attachments.Remove(attachment);
            AttachmentItems.Visibility = _attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = $"Removed {attachment.Name} from attachments.";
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
        var attachments = _attachments.ToArray();
        if (message.Length == 0 && attachments.Length == 0)
        {
            StatusText.Text = "Say something or type a message first.";
            return;
        }

        var messageForModel = ChatAttachmentService.BuildPrompt(message, attachments);
        var defaultMessage = attachments.Length > 0 && attachments.All(attachment => attachment.IsImage)
            ? "Please analyze the attached image(s)."
            : "Please analyze the attached file(s).";
        var displayedMessage = message.Length > 0 ? message : defaultMessage;
        var images = attachments.Where(attachment => attachment.IsImage)
            .Select(attachment => new ChatImage(attachment.MimeType!, attachment.ImageBase64!))
            .ToArray();
        if (attachments.Length > 0)
        {
            displayedMessage += $"{Environment.NewLine}📎 {string.Join(", ", attachments.Select(attachment => attachment.Name))}";
        }

        var provider = SelectedModelProvider;
        if (ModelSelector.SelectedItem is not string model)
        {
            StatusText.Text = provider == LmStudioChatClient.ProviderName
                ? "No LM Studio model is selected. Start its local server, load a model, and choose Refresh models."
                : "No installed Ollama model is selected. Install a model and choose Refresh models.";
            return;
        }

        var entries = _agentEntries[_activeAgent.Kind];
        entries.Add(new ConversationEntry("user", $"You: {displayedMessage}", message));
        var assistantPrefix = $"{model} · {_activeAgent.Name}: ";
        var assistantEntry = new ConversationEntry("assistant", assistantPrefix, string.Empty);
        entries.Add(assistantEntry);
        ConversationScroll.ScrollToEnd();
        Interlocked.Exchange(ref _toolsUsedThisTurn, 0);
        Volatile.Write(ref _activeToolName, null);
        SetBusyState(true);
        StatusText.Text = $"Asking {provider}…";
        SetAssistantActivity("Thinking…");
        var speakProgressUpdates = _handsFreeEnabled;
        long lastAssistantActivityTicks = Environment.TickCount64;
        var hasReceivedModelContent = false;
        var isAwaitingApproval = 0;
        var speechBuffer = new IncrementalSpeechBuffer();
        var speechChannel = Channel.CreateUnbounded<(string Text, bool IsProgressUpdate)>(new UnboundedChannelOptions
        {
            SingleReader = true
        });
        using var speechCancellation = new CancellationTokenSource();
        using var progressCancellation = new CancellationTokenSource();
        _speechCancellation = speechCancellation;
        var speechTask = SpeakReplyStreamAsync(speechChannel.Reader, speechCancellation);
        var progressTask = MonitorAssistantProgressAsync(
            () => Interlocked.Read(ref lastAssistantActivityTicks),
            () => Volatile.Read(ref hasReceivedModelContent),
            () => Volatile.Read(ref isAwaitingApproval) == 1,
            speechChannel.Writer,
            speakProgressUpdates,
            speechCancellation.Token,
            progressCancellation.Token);
        try
        {
            var conversation = _agentConversations[_activeAgent.Kind];
            var workspaceInstructions = _workspaceModeEnabled
                ? _workspaceDirectory is null
                    ? "Workspace mode is on, but no folder is selected; do not use file tools until a folder is selected."
                    : $"Workspace mode is on. File paths must remain inside this selected folder: {_workspaceDirectory}."
                : "Workspace mode is off. File tools may use any file paths accessible to the current Windows user; ask before overwriting an existing file unless the user requested the change.";
            Action<string> onContentReceived = content =>
            {
                Interlocked.Exchange(ref lastAssistantActivityTicks, Environment.TickCount64);
                if (!string.IsNullOrEmpty(content))
                {
                    Volatile.Write(ref hasReceivedModelContent, true);
                }

                void UpdateEntry()
                {
                    assistantEntry.UpdateAssistantReply($"{assistantPrefix}{content}", content);
                    if (!string.IsNullOrEmpty(content))
                    {
                        SetAssistantActivity("Generating response…");
                    }

                    ConversationScroll.ScrollToEnd();
                }

                if (Dispatcher.CheckAccess())
                {
                    UpdateEntry();
                }
                else
                {
                    Dispatcher.Invoke(UpdateEntry);
                }

                foreach (var chunk in speechBuffer.AppendCumulative(content))
                {
                    if (!speechCancellation.IsCancellationRequested)
                    {
                        speechChannel.Writer.TryWrite((chunk, false));
                    }
                }
            };
            Func<OllamaToolCall, CancellationToken, Task<string>> executeToolAsync = async (call, token) =>
            {
                Interlocked.Exchange(ref lastAssistantActivityTicks, Environment.TickCount64);
                Volatile.Write(ref _activeToolName, call.Name);
                SetAssistantActivity($"Using {call.Name.Replace('_', ' ')}…");
                try
                {
                    return await RunAgentToolAsync(call, token, waitingForApproval =>
                    {
                        Volatile.Write(ref isAwaitingApproval, waitingForApproval ? 1 : 0);
                        Interlocked.Exchange(ref lastAssistantActivityTicks, Environment.TickCount64);
                        SetAssistantActivity(waitingForApproval
                            ? "Waiting for your approval…"
                            : "Continuing the response…");
                    });
                }
                finally
                {
                    Volatile.Write(ref _activeToolName, null);
                    Interlocked.Exchange(ref lastAssistantActivityTicks, Environment.TickCount64);
                    SetAssistantActivity("Thinking…");
                }
            };
            var systemPrompt = $"{_activeAgent.SystemPrompt} {workspaceInstructions}";
            var toolDefinitions = _agentTools.GetAllToolDefinitions();
            var result = IsLmStudioSelected
                ? await _lmStudio.GetAgentReplyAsync(
                    conversation, messageForModel, model, systemPrompt, toolDefinitions, executeToolAsync,
                    _windowCancellation.Token, onContentReceived, images)
                : await _ollama.GetAgentReplyAsync(
                    conversation, messageForModel, model, systemPrompt, toolDefinitions, executeToolAsync,
                    _windowCancellation.Token, onContentReceived, GetSelectedGpuOffloadLayers(), images);
            progressCancellation.Cancel();
            await progressTask;
            var reply = result.Content;
            var tokensPerSecondText = result.TokensPerSecond is { } tokensPerSecond
                ? $"Tokens per second: {tokensPerSecond:F1} tokens/sec"
                : "Tokens per second: unavailable";
            assistantEntry.UpdateAssistantReply($"{assistantPrefix}{reply}", reply, tokensPerSecondText);
            SetAssistantActivity("Preparing the spoken response…");
            conversation.Add(new ChatMessage("user", messageForModel) { Images = images });
            conversation.Add(new ChatMessage("assistant", reply));
            ConversationScroll.ScrollToEnd();
            MessageInput.Clear();
            _attachments.Clear();
            AttachmentItems.Visibility = Visibility.Collapsed;
            if (!speechCancellation.IsCancellationRequested)
            {
                foreach (var chunk in speechBuffer.Complete(reply))
                {
                    speechChannel.Writer.TryWrite((chunk, false));
                }
            }

            speechChannel.Writer.TryComplete();
            if (!await speechTask)
            {
                StatusText.Text = "Ready.";
            }
        }
        catch (Exception exception)
        {
            progressCancellation.Cancel();
            await progressTask;
            speechChannel.Writer.TryComplete();
            await speechTask;
            if (!_windowCancellation.IsCancellationRequested)
            {
                if (assistantEntry.SpeechText.Length == 0)
                {
                    entries.Remove(assistantEntry);
                }
                else
                {
                    assistantEntry.UpdateAssistantReply(
                        assistantEntry.Content,
                        assistantEntry.SpeechText,
                        "Response incomplete; generation rate unavailable.");
                }

                StatusText.Text = exception.Message;
            }
        }
        finally
        {
            progressCancellation.Cancel();
            await progressTask;
            speechChannel.Writer.TryComplete();
            if (!speechTask.IsCompleted)
            {
                speechCancellation.Cancel();
                await speechTask;
            }

            if (ReferenceEquals(_speechCancellation, speechCancellation))
            {
                _speechCancellation = null;
            }

            if (!_windowCancellation.IsCancellationRequested)
            {
                SetAssistantActivity(null);
                SetBusyState(false);
            }
        }
    }

    private async Task<string> RunAgentToolAsync(
        OllamaToolCall call,
        CancellationToken cancellationToken,
        Action<bool>? approvalWaitChanged = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var availableTools = _agentTools.GetAllToolDefinitions();
        if (!availableTools.Any(tool => tool.Name.Equals(call.Name, StringComparison.Ordinal)))
        {
            return "This tool is not available to the assistant and was not run.";
        }

        ApplicationLaunchTarget? applicationTarget = null;
        try
        {
            if (call.Name == "open_application")
            {
                applicationTarget = _agentTools.ResolveApplicationLaunchTarget(
                    GetRequiredToolArgument(call, "application"));
            }
        }
        catch (Exception exception)
        {
            return $"The requested tool call could not be prepared and was not run: {exception.Message}";
        }

        ConversationEntry? approvalEntry = null;
        if (_agentTools.RequiresUserApproval(call.Name))
        {
            var approvalDetails = JsonSerializer.Serialize(
                call.Arguments,
                new JsonSerializerOptions { WriteIndented = true });
            approvalEntry = ConversationEntry.CreateApprovalRequest(
                $"Assistant requests permission to run this command:{Environment.NewLine}{approvalDetails}");
            _agentEntries[_activeAgent.Kind].Add(approvalEntry);
            ConversationScroll.ScrollToEnd();
            StatusText.Text = "Review the command in the conversation, then approve it once or deny it.";

            bool approved;
            approvalWaitChanged?.Invoke(true);
            try
            {
                approved = await approvalEntry.WaitForApprovalAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                approvalEntry.MarkApprovalCancelled();
                throw;
            }
            finally
            {
                approvalWaitChanged?.Invoke(false);
            }

            if (!approved)
            {
                return "The user declined this command. Do not retry it; ask how they would like to proceed.";
            }
        }

        try
        {
            Interlocked.Increment(ref _toolsUsedThisTurn);
            SetAssistantActivity($"Running {call.Name.Replace('_', ' ')}…");
            var result = await _agentTools.ExecuteInWorkspaceModeAsync(
                call, _workspaceDirectory, _workspaceModeEnabled, cancellationToken, applicationTarget);
            approvalEntry?.SetApprovalOutcome($"Completed: {result}");
            return result;
        }
        catch (OperationCanceledException)
        {
            approvalEntry?.SetApprovalOutcome("Cancelled before the requested command completed.");
            throw;
        }
        catch (Exception exception)
        {
            approvalEntry?.SetApprovalOutcome($"Failed: {exception.Message}");
            return $"The tool call failed: {exception.Message}";
        }
    }

    private static string GetRequiredToolArgument(OllamaToolCall call, string propertyName)
    {
        if (call.Arguments.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !call.Arguments.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != System.Text.Json.JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidOperationException($"The tool request is missing a valid '{propertyName}' value.");
        }

        return value.GetString()!;
    }

    private void ApproveTool_Click(object sender, RoutedEventArgs e) => ResolveToolApproval(sender, true);

    private void DenyTool_Click(object sender, RoutedEventArgs e) => ResolveToolApproval(sender, false);

    private void ResolveToolApproval(object sender, bool approved)
    {
        if (sender is not FrameworkElement { DataContext: ConversationEntry entry } ||
            !entry.TryResolveApproval(approved))
        {
            return;
        }

        StatusText.Text = approved ? "Command approved once. Waiting for the result." : "Command denied; nothing was run.";
        SetAssistantActivity(approved ? "Running the approved command…" : "Continuing the response…");
        ConversationScroll.ScrollToEnd();
    }

    private async Task MonitorAssistantProgressAsync(
        Func<long> getLastActivityTicks,
        Func<bool> hasReceivedContent,
        Func<bool> isAwaitingApproval,
        ChannelWriter<(string Text, bool IsProgressUpdate)> speechChannel,
        bool speakProgressUpdates,
        CancellationToken speechCancellationToken,
        CancellationToken cancellationToken)
    {
        long lastProgressTicks = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (isAwaitingApproval())
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
                    continue;
                }

                var hasContent = hasReceivedContent();
                var delayMilliseconds = lastProgressTicks == 0
                    ? hasContent ? StreamAssistantProgressDelayMilliseconds : InitialAssistantProgressDelayMilliseconds
                    : RepeatedAssistantProgressDelayMilliseconds;
                var referenceTicks = Math.Max(getLastActivityTicks(), lastProgressTicks);
                var elapsedMilliseconds = Environment.TickCount64 - referenceTicks;
                if (elapsedMilliseconds < delayMilliseconds)
                {
                    var remainingMilliseconds = delayMilliseconds - elapsedMilliseconds;
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(remainingMilliseconds, 500)), cancellationToken);
                    continue;
                }

                hasContent = hasReceivedContent();
                if (Volatile.Read(ref _activeToolName) is null)
                {
                    SetAssistantActivity(hasContent ? "Still generating the response…" : "Still thinking…");
                    if (speakProgressUpdates && _handsFreeEnabled && !hasContent && !_isSpeechChunkPlaying &&
                        !speechCancellationToken.IsCancellationRequested)
                    {
                        var update = lastProgressTicks == 0
                            ? "I'm thinking about your request."
                            : "I'm still working on your request.";
                        speechChannel.TryWrite((update, true));
                    }
                }

                lastProgressTicks = Environment.TickCount64;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task SpeakReplyAsync(string reply)
    {
        using var speechCancellation = new CancellationTokenSource();
        _speechCancellation = speechCancellation;
        try
        {
            BeginSpeechPlayback("Playing reply aloud…");
            await SpeakTextAsync(reply, speechCancellation.Token);
            StatusText.Text = "Ready.";
        }
        catch (OperationCanceledException) when (speechCancellation.IsCancellationRequested)
        {
            StatusText.Text = "Speech stopped. The reply remains in the conversation.";
        }
        catch (Exception exception)
        {
            var engineName = GetSelectedSpeechEngineName();
            StatusText.Text = $"Reply received, but {engineName} couldn't speak it: {exception.Message}";
        }
        finally
        {
            await FinishSpeechPlaybackAsync(speechCancellation);
        }
    }

    private async Task<bool> SpeakReplyStreamAsync(ChannelReader<(string Text, bool IsProgressUpdate)> chunks,
        CancellationTokenSource speechCancellation)
    {
        var playbackStarted = false;
        try
        {
            await foreach (var item in chunks.ReadAllAsync(speechCancellation.Token))
            {
                var chunk = item.Text;
                if (string.IsNullOrWhiteSpace(SpeechTextFormatter.FormatForSpeech(chunk)))
                {
                    continue;
                }

                SetAssistantActivity(item.IsProgressUpdate
                    ? "Speaking a progress update aloud…"
                    : "Speaking response aloud…");
                if (!playbackStarted)
                {
                    BeginSpeechPlayback(item.IsProgressUpdate
                        ? "Speaking a progress update aloud…"
                        : "Speaking response aloud…");
                    playbackStarted = true;
                }

                _isSpeechChunkPlaying = true;
                try
                {
                    await SpeakTextAsync(chunk, speechCancellation.Token);
                }
                finally
                {
                    _isSpeechChunkPlaying = false;
                }
            }

            if (playbackStarted)
            {
                StatusText.Text = "Ready.";
            }
        }
        catch (OperationCanceledException) when (speechCancellation.IsCancellationRequested)
        {
            if (playbackStarted && !_windowCancellation.IsCancellationRequested)
            {
                StatusText.Text = "Speech stopped. The reply remains in the conversation.";
            }
        }
        catch (Exception exception)
        {
            if (!_windowCancellation.IsCancellationRequested)
            {
                var engineName = GetSelectedSpeechEngineName();
                StatusText.Text = $"Reply is being generated, but {engineName} couldn't speak it: {exception.Message}";
            }

            speechCancellation.Cancel();
        }
        finally
        {
            if (playbackStarted)
            {
                await FinishSpeechPlaybackAsync(speechCancellation);
            }
            else if (ReferenceEquals(_speechCancellation, speechCancellation))
            {
                _speechCancellation = null;
            }
        }

        return playbackStarted;
    }

    private void BeginSpeechPlayback(string activity)
    {
        _isSpeaking = true;
        _speechActivity = 0.65f;
        if (_handsFreeEnabled && _microphoneCapture.IsRecording &&
            _handsFreeActivityDetector.HasPotentialSpeech)
        {
            Interlocked.Exchange(ref _handsFreeSpeechActivityDuringPlayback, 1);
        }

        if (_handsFreeEnabled && !_microphoneCapture.IsRecording)
        {
            TryStartMicrophoneCapture();
        }

        StatusText.Text = _handsFreeEnabled
            ? "Speaking reply aloud; listening for ‘stop talking’ or ‘stop speaking’."
            : "Speaking reply aloud…";
        SetAssistantActivity(activity);
        VisualizerStatusText.Text = "AI SPEAKING";
        _visualizerTimer.Start();
        StopSpeakingButton.IsEnabled = true;
    }

    private async Task SpeakTextAsync(string text, CancellationToken cancellationToken)
    {
        if (IsVoiceStudioEngineSelected)
        {
            if (VoiceSelector.SelectedItem is not VoiceStudioVoice voiceStudioVoice)
            {
                throw new InvalidOperationException("Choose an available VoiceStudio voice before playing speech.");
            }

            await _voiceStudio.SpeakAsync(text, voiceStudioVoice, cancellationToken);
        }
        else if (IsPiperEngineSelected)
        {
            if (VoiceSelector.SelectedItem is not PiperVoiceModel piperVoice)
            {
                throw new InvalidOperationException("Choose an installed Piper voice before playing speech.");
            }

            await _piperSpeech.SpeakAsync(text, piperVoice, cancellationToken);
        }
        else
        {
            await _speech.SpeakAsync(text, VoiceSelector.SelectedItem as string, cancellationToken);
        }
    }

    private string GetSelectedSpeechEngineName() => IsVoiceStudioEngineSelected
        ? VoiceStudioSpeechService.EngineName
        : IsPiperEngineSelected ? PiperSpeechService.EngineName : WindowsSpeechService.EngineName;

    private Task<string> TranscribeAudioAsync(byte[] audio, CancellationToken cancellationToken) =>
        IsVoiceStudioEngineSelected
            ? _voiceStudio.TranscribeAsync(audio, cancellationToken)
            : Task.Run(() => _whisper.TranscribeAsync(audio, cancellationToken), cancellationToken);

    private async Task FinishSpeechPlaybackAsync(CancellationTokenSource speechCancellation)
    {
        if (ReferenceEquals(_speechCancellation, speechCancellation))
        {
            _speechCancellation = null;
        }

        StopSpeakingButton.IsEnabled = false;
        _isSpeechChunkPlaying = false;
        SetAssistantActivity(null);
        var hadSpeechActivity = Interlocked.Exchange(ref _handsFreeSpeechActivityDuringPlayback, 0) == 1;
        ResetVisualizer();
        if (_handsFreeEnabled)
        {
            if (!hadSpeechActivity && _microphoneCapture.IsRecording)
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
        UpdateWorkspaceControls();
        UpdateAttachmentControls();
    }

    private void SetAssistantActivity(string? activity)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => SetAssistantActivity(activity));
            return;
        }

        var hasActivity = !string.IsNullOrWhiteSpace(activity);
        if (hasActivity && _isBusy)
        {
            var activeToolName = Volatile.Read(ref _activeToolName);
            var activeToolText = activeToolName is null
                ? string.Empty
                : $"Current tool: {activeToolName.Replace('_', ' ')} · ";
            activity = $"{activity} · {activeToolText}Tools used this turn: {Volatile.Read(ref _toolsUsedThisTurn)}";
        }

        AssistantActivityText.Text = activity ?? string.Empty;
        AssistantActivityPanel.Visibility = hasActivity ? Visibility.Visible : Visibility.Collapsed;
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
        UpdateWorkspaceControls(isRecording);
        UpdateAttachmentControls(isRecording);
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
        RefreshVoicesButton.IsEnabled = canChangeVoice && !_isRefreshingVoices;
        OpenPiperVoicesFolderButton.IsEnabled = canChangeVoice && IsPiperEngineSelected;
    }

    private void UpdateAttachmentControls(bool? isRecording = null)
    {
        var canAttach = !_isBusy && !(isRecording ?? _microphoneCapture.IsRecording);
        AddAttachmentButton.IsEnabled = canAttach;
        AttachmentItems.IsEnabled = canAttach;
        if (!canAttach)
        {
            FileDropOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateRecordingButtonState(bool? isRecording = null)
    {
        var recording = isRecording ?? _microphoneCapture.IsRecording;
        UpdateMicrophoneIcon(recording);
        StartRecordingButton.ToolTip = recording ? "Stop recording" : "Start recording";
        StartRecordingButton.IsEnabled = !_isBusy && (recording ||
            ((IsVoiceStudioEngineSelected || _whisper.IsModelAvailable) && MicrophoneSelector.Items.Count > 0));
        UpdateHandsFreeButtonState();
    }

    private void UpdateHandsFreeButtonState()
    {
        HandsFreeButton.IsEnabled = _handsFreeEnabled || !_isBusy;
        HandsFreeButton.ToolTip = _handsFreeEnabled
            ? "Listening for the wake word and stop commands during playback; click to turn off"
            : "Listen for the configured wake word";
        WakeWordInput.IsEnabled = !_handsFreeEnabled && !_isBusy;
        WakeWordSensitivitySlider.IsEnabled = !_handsFreeEnabled && !_isBusy;
        StopCommandSensitivitySlider.IsEnabled = !_handsFreeEnabled && !_isBusy;
        SetMessageInputVisibility(!_handsFreeEnabled);
    }

    private void SetMessageInputVisibility(bool isVisible)
    {
        if (_messageInputVisible == isVisible)
        {
            return;
        }

        _messageInputVisible = isVisible;
        const double inputHeight = 68;
        const double slideDistance = 20;

        var transform = MessageInput.RenderTransform as TranslateTransform;
        if (transform is null)
        {
            transform = new TranslateTransform();
            MessageInput.RenderTransform = transform;
        }

        var wasCollapsed = MessageInput.Visibility == Visibility.Collapsed;
        var fromHeight = wasCollapsed ? 0 : MessageInput.Height;
        var fromOpacity = wasCollapsed ? 0 : MessageInput.Opacity;
        var fromOffset = wasCollapsed ? slideDistance : transform.Y;
        MessageInput.BeginAnimation(FrameworkElement.HeightProperty, null);
        MessageInput.BeginAnimation(UIElement.OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        MessageInput.Height = fromHeight;
        MessageInput.Opacity = fromOpacity;
        transform.Y = fromOffset;

        if (!IsLoaded)
        {
            ApplyMessageInputVisibility(isVisible, inputHeight, transform);
            return;
        }

        if (isVisible)
        {
            MessageInput.Visibility = Visibility.Visible;
        }

        var duration = TimeSpan.FromMilliseconds(240);
        var easing = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var heightAnimation = new DoubleAnimation(fromHeight, isVisible ? inputHeight : 0, duration)
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop
        };
        heightAnimation.Completed += (_, _) =>
        {
            if (_messageInputVisible != isVisible)
            {
                return;
            }

            MessageInput.BeginAnimation(FrameworkElement.HeightProperty, null);
            MessageInput.BeginAnimation(UIElement.OpacityProperty, null);
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            ApplyMessageInputVisibility(isVisible, inputHeight, transform);
        };

        MessageInput.BeginAnimation(FrameworkElement.HeightProperty, heightAnimation);
        MessageInput.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(fromOpacity, isVisible ? 1 : 0, duration)
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop
        });
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(fromOffset, isVisible ? 0 : slideDistance, duration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            });
    }

    private void ApplyMessageInputVisibility(bool isVisible, double inputHeight, TranslateTransform transform)
    {
        MessageInput.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
        MessageInput.Height = isVisible ? inputHeight : 0;
        MessageInput.Opacity = 1;
        transform.Y = 0;
    }

    private string GetHandsFreeListeningStatus() => _handsFreeWakeWordActivated
        ? $"Wake word heard. Say your request within {WakeWordActivationTimeoutSeconds} seconds."
        : $"Hands-free is on. Say ‘{WakeWordInput.Text.Trim()}’ to wake; say ‘stop talking’ or ‘stop speaking’ during a reply.";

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

}