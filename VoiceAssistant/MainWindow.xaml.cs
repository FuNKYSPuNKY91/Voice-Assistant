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
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using VoiceAssistant.Models;
using VoiceAssistant.Services;

namespace VoiceAssistant;

public partial class MainWindow : Window
{
    private const int WakeWordActivationTimeoutSeconds = 8;
    private readonly MicrophoneCaptureService _microphoneCapture = new();
    private readonly WindowsSpeechService _speech = new();
    private readonly PiperSpeechService _piperSpeech;
    private readonly WhisperSpeechService _whisper = new();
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
    private bool _isBusy;
    private bool _isRefreshingModels;
    private bool _isLoadingModel;
    private bool _isSpeaking;
    private bool _handsFreeEnabled;
    private bool _handsFreeWakeWordActivated;
    private bool _isProcessingHandsFreeUtterance;
    private bool _workspaceModeEnabled = true;
    private int _handsFreeSpeechActivityDuringPlayback;
    private float _speechActivity;
    private double _visualizerPhase;
    private DateTimeOffset _handsFreeWakeWordExpiresAt;
    private string? _pendingHandsFreeCommand;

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
        GpuOffloadSlider.ValueChanged += GpuOffloadSlider_ValueChanged;
        _settings = _settingsStore.Load();
        ModelProviderSelector.ItemsSource = new[] { OllamaChatClient.ProviderName, LmStudioChatClient.ProviderName };
        ModelProviderSelector.SelectedItem = string.Equals(_settings.ModelProvider, LmStudioChatClient.ProviderName,
            StringComparison.OrdinalIgnoreCase)
            ? LmStudioChatClient.ProviderName
            : OllamaChatClient.ProviderName;
        GpuOffloadSlider.Value = Math.Clamp(_settings.GpuOffloadLayers, -1, 128);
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
        _lmStudio.Dispose();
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
        var isExpanded = SettingsPanel.Visibility != Visibility.Visible;
        SettingsPanel.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;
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
            StatusText.Text = _workspaceModeEnabled
                ? $"Workspace selected. File tools are restricted to {_workspaceDirectory}."
                : "Workspace folder saved. Turn on workspace mode to restrict file tools to it.";
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Couldn't use that workspace folder: {exception.Message}";
        }
    }

    private void UpdateWorkspaceControls(bool? isRecording = null)
    {
        var canChangeWorkspaceMode = !_isBusy && !(isRecording ?? _microphoneCapture.IsRecording);
        WorkspaceModeToggle.IsEnabled = canChangeWorkspaceMode;
        ChooseWorkspaceButton.IsEnabled = canChangeWorkspaceMode;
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
                ModelProvider = SelectedModelProvider,
                OllamaModel = IsLmStudioSelected
                    ? _settings.OllamaModel
                    : ModelSelector.SelectedItem as string ?? _settings.OllamaModel,
                LmStudioModel = IsLmStudioSelected
                    ? ModelSelector.SelectedItem as string ?? _settings.LmStudioModel
                    : _settings.LmStudioModel,
                GpuOffloadLayers = (int)Math.Round(GpuOffloadSlider.Value),
                SpeechVoice = IsPiperEngineSelected ? _settings.SpeechVoice : VoiceSelector.SelectedItem as string,
                SpeechEngine = SpeechEngineSelector.SelectedItem as string,
                PiperVoice = IsPiperEngineSelected
                    ? (VoiceSelector.SelectedItem as PiperVoiceModel)?.Name
                    : _settings.PiperVoice,
                WorkspaceDirectory = _workspaceDirectory,
                WorkspaceModeEnabled = _workspaceModeEnabled,
                WakeWord = WakeWordInput.Text.Trim()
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
            Interlocked.Exchange(ref _handsFreeSpeechActivityDuringPlayback, 1);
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
        StatusText.Text = _isSpeaking
            ? "Checking the wake word in captured speech…"
            : "Speech detected. Transcribing with Whisper…";
        await ProcessHandsFreeUtteranceAsync(_isSpeaking);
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
            _handsFreeWakeWordActivated = false;
            _pendingHandsFreeCommand = null;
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

        if (!WakeWordMatcher.IsValidWakeWord(WakeWordInput.Text))
        {
            HandsFreeButton.IsChecked = false;
            StatusText.Text = "Enter a wake word before enabling hands-free mode.";
            UpdateHandsFreeButtonState();
            return;
        }

        if (_isBusy && !_handsFreeEnabled)
        {
            HandsFreeButton.IsChecked = false;
            return;
        }

        _handsFreeEnabled = true;
        _handsFreeWakeWordActivated = false;
        _handsFreeActivityDetector.Reset();
        if (!_microphoneCapture.IsRecording && !TryStartMicrophoneCapture())
        {
            _handsFreeEnabled = false;
            HandsFreeButton.IsChecked = false;
            UpdateHandsFreeButtonState();
            return;
        }

        _handsFreeTimer.Start();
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

    private async Task StopRecordingAsync(bool requireWakeWord = false)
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

    private async Task ProcessHandsFreeUtteranceAsync(bool checkingForInterruption = false)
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
            var recognizedText = await Task.Run(
                () => _whisper.TranscribeAsync(audio, _windowCancellation.Token),
                _windowCancellation.Token);
            _isProcessingHandsFreeUtterance = false;

            if (checkingForInterruption)
            {
                var now = DateTimeOffset.UtcNow;
                if (_handsFreeWakeWordActivated && now >= _handsFreeWakeWordExpiresAt)
                {
                    _handsFreeWakeWordActivated = false;
                }

                var hasInterruptionCommand = WakeWordMatcher.TryExtractInterruptionCommand(
                    recognizedText,
                    WakeWordInput.Text,
                    _handsFreeWakeWordActivated,
                    _handsFreeWakeWordExpiresAt,
                    now,
                    out var interruptionCommand);
                if (WakeWordMatcher.IsStopTalkingCommand(recognizedText) ||
                    (hasInterruptionCommand && WakeWordMatcher.IsStopTalkingCommand(interruptionCommand)))
                {
                    _handsFreeWakeWordActivated = false;
                    if (_isSpeaking && _speechCancellation is not null)
                    {
                        StatusText.Text = "Stopping the spoken reply by voice command…";
                        _speechCancellation.Cancel();
                    }
                }
                else if (hasInterruptionCommand)
                {
                    _handsFreeWakeWordActivated = false;
                    if (string.IsNullOrWhiteSpace(interruptionCommand))
                    {
                        _handsFreeWakeWordActivated = true;
                        _handsFreeWakeWordExpiresAt = now.AddSeconds(WakeWordActivationTimeoutSeconds);
                        shouldRestoreListeningStatus = true;
                    }
                    else
                    {
                        _pendingHandsFreeCommand = interruptionCommand;
                        StatusText.Text = "Wake word recognized. Stopping the spoken reply…";
                    }

                    _speechCancellation?.Cancel();
                }
            }
            else if (_handsFreeWakeWordActivated)
            {
                _handsFreeWakeWordActivated = false;
                MessageInput.Text = recognizedText;
                await SendMessageAsync(recognizedText);
                shouldRestoreListeningStatus = true;
            }
            else if (WakeWordMatcher.TryExtractCommand(recognizedText, WakeWordInput.Text, out var command))
            {
                if (string.IsNullOrWhiteSpace(command))
                {
                    _handsFreeWakeWordActivated = true;
                    _handsFreeWakeWordExpiresAt = DateTimeOffset.UtcNow
                        .AddSeconds(WakeWordActivationTimeoutSeconds);
                    StatusText.Text = GetHandsFreeListeningStatus();
                    shouldRestoreListeningStatus = true;
                }
                else
                {
                    MessageInput.Text = command;
                    await SendMessageAsync(command);
                    shouldRestoreListeningStatus = true;
                }
            }
            else
            {
                StatusText.Text = $"Wake word not heard in ‘{recognizedText}’. Say ‘{WakeWordInput.Text.Trim()}’ to wake.";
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

            if (_pendingHandsFreeCommand is not null && !_isBusy && !_isSpeaking)
            {
                await SendPendingHandsFreeCommandAsync();
            }
        }
    }

    private async Task SendPendingHandsFreeCommandAsync()
    {
        if (_pendingHandsFreeCommand is not { } command)
        {
            return;
        }

        _pendingHandsFreeCommand = null;
        if (!_handsFreeEnabled || _windowCancellation.IsCancellationRequested)
        {
            return;
        }

        MessageInput.Text = command;
        await SendMessageAsync(command);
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
            await SendPendingHandsFreeCommandAsync();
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
        SetBusyState(true);
        StatusText.Text = $"Asking {provider}…";
        var speechBuffer = new IncrementalSpeechBuffer();
        var speechChannel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true
        });
        using var speechCancellation = new CancellationTokenSource();
        _speechCancellation = speechCancellation;
        var speechTask = SpeakReplyStreamAsync(speechChannel.Reader, speechCancellation);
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
                void UpdateEntry()
                {
                    assistantEntry.UpdateAssistantReply($"{assistantPrefix}{content}", content);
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
                        speechChannel.Writer.TryWrite(chunk);
                    }
                }
            };
            var systemPrompt = $"{_activeAgent.SystemPrompt} {workspaceInstructions}";
            var toolDefinitions = _agentTools.GetAllToolDefinitions();
            var result = IsLmStudioSelected
                ? await _lmStudio.GetAgentReplyAsync(
                    conversation, messageForModel, model, systemPrompt, toolDefinitions, RunAgentToolAsync,
                    _windowCancellation.Token, onContentReceived, images)
                : await _ollama.GetAgentReplyAsync(
                    conversation, messageForModel, model, systemPrompt, toolDefinitions, RunAgentToolAsync,
                    _windowCancellation.Token, onContentReceived, GetSelectedGpuOffloadLayers(), images);
            var reply = result.Content;
            var tokensPerSecondText = result.TokensPerSecond is { } tokensPerSecond
                ? $"Tokens per second: {tokensPerSecond:F1} tokens/sec"
                : "Tokens per second: unavailable";
            assistantEntry.UpdateAssistantReply($"{assistantPrefix}{reply}", reply, tokensPerSecondText);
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
                    speechChannel.Writer.TryWrite(chunk);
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
                SetBusyState(false);
                await SendPendingHandsFreeCommandAsync();
            }
        }
    }

    private async Task<string> RunAgentToolAsync(OllamaToolCall call, CancellationToken cancellationToken)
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
            try
            {
                approved = await approvalEntry.WaitForApprovalAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                approvalEntry.MarkApprovalCancelled();
                throw;
            }

            if (!approved)
            {
                return "The user declined this command. Do not retry it; ask how they would like to proceed.";
            }
        }

        try
        {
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
        ConversationScroll.ScrollToEnd();
    }

    private async Task SpeakReplyAsync(string reply)
    {
        using var speechCancellation = new CancellationTokenSource();
        _speechCancellation = speechCancellation;
        try
        {
            BeginSpeechPlayback();
            await SpeakTextAsync(reply, speechCancellation.Token);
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
            await FinishSpeechPlaybackAsync(speechCancellation);
        }
    }

    private async Task<bool> SpeakReplyStreamAsync(ChannelReader<string> chunks,
        CancellationTokenSource speechCancellation)
    {
        var playbackStarted = false;
        try
        {
            await foreach (var chunk in chunks.ReadAllAsync(speechCancellation.Token))
            {
                if (string.IsNullOrWhiteSpace(SpeechTextFormatter.FormatForSpeech(chunk)))
                {
                    continue;
                }

                if (!playbackStarted)
                {
                    BeginSpeechPlayback();
                    playbackStarted = true;
                }

                await SpeakTextAsync(chunk, speechCancellation.Token);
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
                var engineName = IsPiperEngineSelected ? "Piper" : "Windows";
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

    private void BeginSpeechPlayback()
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

        StatusText.Text = "Speaking reply aloud…";
        VisualizerStatusText.Text = "AI SPEAKING";
        _visualizerTimer.Start();
        StopSpeakingButton.IsEnabled = true;
    }

    private async Task SpeakTextAsync(string text, CancellationToken cancellationToken)
    {
        if (IsPiperEngineSelected)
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

    private async Task FinishSpeechPlaybackAsync(CancellationTokenSource speechCancellation)
    {
        if (ReferenceEquals(_speechCancellation, speechCancellation))
        {
            _speechCancellation = null;
        }

        StopSpeakingButton.IsEnabled = false;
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
        RefreshVoicesButton.IsEnabled = canChangeVoice;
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
            (_whisper.IsModelAvailable && MicrophoneSelector.Items.Count > 0));
        UpdateHandsFreeButtonState();
    }

    private void UpdateHandsFreeButtonState()
    {
        HandsFreeButton.IsEnabled = _handsFreeEnabled || !_isBusy;
        HandsFreeButton.ToolTip = _handsFreeEnabled
            ? "Turn hands-free listening off"
            : "Listen for the configured wake word";
        WakeWordInput.IsEnabled = !_handsFreeEnabled && !_isBusy;
    }

    private string GetHandsFreeListeningStatus() => _handsFreeWakeWordActivated
        ? $"Wake word heard. Say your request within {WakeWordActivationTimeoutSeconds} seconds."
        : $"Hands-free is on. Say ‘{WakeWordInput.Text.Trim()}’ to wake.";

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