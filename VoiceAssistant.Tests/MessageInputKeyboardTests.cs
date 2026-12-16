using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using VoiceAssistant;
using VoiceAssistant.Models;
using VoiceAssistant.Services;
using Xunit;
using WpfPath = System.Windows.Shapes.Path;
using WpfRectangle = System.Windows.Shapes.Rectangle;

namespace VoiceAssistant.Tests;

public sealed class MessageInputKeyboardTests
{
    [Fact]
    public void PromptLayoutRecordingToggleAndEnterSend_AreHandled()
    {
        RunOnStaThread(() =>
        {
            var application = new App();
            application.InitializeComponent();
            var directory = Path.Combine(AppContext.BaseDirectory, "ThemeTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var store = new UserSettingsStore(Path.Combine(directory, "settings.json"));
            store.Save(new UserSettings { IsDarkMode = true });
            var piperVoiceDirectory = Path.Combine(directory, "PiperVoices");
            Directory.CreateDirectory(piperVoiceDirectory);
            var piperModelPath = Path.Combine(piperVoiceDirectory, "en_US-lessac-medium.onnx");
            File.WriteAllBytes(piperModelPath, []);
            File.WriteAllText(piperModelPath + ".json", "{}");
            var piperSpeech = new PiperSpeechService(piperVoiceDirectory, Path.Combine(directory, "piper.exe"));
            var window = new MainWindow(store, piperSpeech);
            try
            {
                var input = GetNamedControl<TextBox>(window, "MessageInput");
                var handsFreeButton = GetNamedControl<ToggleButton>(window, "HandsFreeButton");
                var recordingButton = GetNamedControl<Button>(window, "StartRecordingButton");
                var microphoneIcon = GetNamedControl<WpfPath>(window, "RecordingMicrophoneIcon");
                var stopSpeakingButton = GetNamedControl<Button>(window, "StopSpeakingButton");
                var sendButton = GetNamedControl<Button>(window, "SendButton");
                var recordingActions = GetNamedControl<StackPanel>(window, "RecordingActions");
                var bottomBar = GetNamedControl<Grid>(window, "BottomBar");
                var visualizerPanel = GetNamedControl<Border>(window, "VisualizerPanel");
                var visualizerBars = GetNamedControl<ItemsControl>(window, "VisualizerBars");
                var visualizerStatus = GetNamedControl<TextBlock>(window, "VisualizerStatusText");
                var conversationItems = GetNamedControl<ItemsControl>(window, "ConversationItems");
                var modelSelector = GetNamedControl<ComboBox>(window, "ModelSelector");
                var microphoneSelector = GetNamedControl<ComboBox>(window, "MicrophoneSelector");
                var refreshModelsButton = GetNamedControl<Button>(window, "RefreshModelsButton");
                var speechEngineSelector = GetNamedControl<ComboBox>(window, "SpeechEngineSelector");
                var voiceSelector = GetNamedControl<ListBox>(window, "VoiceSelector");
                var voiceLabel = GetNamedControl<TextBlock>(window, "VoiceLabel");
                var openPiperVoicesFolderButton = GetNamedControl<Button>(window, "OpenPiperVoicesFolderButton");
                var themeToggle = GetNamedControl<CheckBox>(window, "ThemeToggle");
                var status = GetNamedControl<TextBlock>(window, "StatusText");
                var ufoViewport = GetNamedControl<Viewport3D>(window, "UfoViewport");
                var setRecordingState = window.GetType().GetMethod("SetRecordingState", BindingFlags.Instance | BindingFlags.NonPublic)
                                        ?? throw new InvalidOperationException("Recording state method was not found.");
                var setBusyState = window.GetType().GetMethod("SetBusyState", BindingFlags.Instance | BindingFlags.NonPublic)
                                   ?? throw new InvalidOperationException("Busy state method was not found.");
                var updateModelControls = window.GetType().GetMethod("UpdateModelControls", BindingFlags.Instance | BindingFlags.NonPublic)
                                          ?? throw new InvalidOperationException("Model control state method was not found.");
                var drawVisualizer = window.GetType().GetMethod("DrawVisualizer", BindingFlags.Instance | BindingFlags.NonPublic)
                                     ?? throw new InvalidOperationException("Visualizer drawing method was not found.");
                var spinUfo = window.GetType().GetMethod("UfoSpinTimer_Tick", BindingFlags.Instance | BindingFlags.NonPublic)
                              ?? throw new InvalidOperationException("UFO spin handler was not found.");

                Assert.Equal(WindowsSpeechService.EngineName, speechEngineSelector.SelectedItem);
                Assert.Equal("Microsoft voice", voiceLabel.Text);
                speechEngineSelector.SelectedItem = PiperSpeechService.EngineName;
                Assert.Equal("Piper voice", voiceLabel.Text);
                Assert.Equal(PiperSpeechService.DefaultVoiceName,
                    Assert.IsType<PiperVoiceModel>(voiceSelector.SelectedItem).Name);
                Assert.Contains(voiceSelector.Items.Cast<PiperVoiceModel>(), voice =>
                    voice.Name == "en_US-lessac-medium");
                Assert.Contains(voiceSelector.Items.Cast<PiperVoiceModel>(), voice =>
                    voice.Name == "en_US-kathleen-medium");
                Assert.Equal(Visibility.Visible, openPiperVoicesFolderButton.Visibility);
                speechEngineSelector.SelectedItem = WindowsSpeechService.EngineName;
                Assert.Equal("Microsoft voice", voiceLabel.Text);

                Assert.True(input.MinHeight >= 100);
                Assert.True(input.AcceptsReturn);
                Assert.Equal(VerticalAlignment.Top, input.VerticalContentAlignment);
                Assert.Equal(Color.FromRgb(34, 34, 34), Assert.IsType<SolidColorBrush>(input.Background).Color);
                Assert.Equal(Color.FromRgb(0, 255, 0), Assert.IsType<SolidColorBrush>(input.SelectionBrush).Color);
                Assert.Equal(Color.FromRgb(0, 255, 0), Assert.IsType<SolidColorBrush>(input.CaretBrush).Color);
                Assert.Null(input.FocusVisualStyle);
                Assert.Equal("Hands free", handsFreeButton.Content);
                Assert.Equal(0, recordingActions.Children.IndexOf(handsFreeButton));
                Assert.Equal(1, recordingActions.Children.IndexOf(recordingButton));
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(handsFreeButton.Background).Color);
                Assert.Equal("Segoe UI", handsFreeButton.FontFamily.Source);
                Assert.Equal(Color.FromRgb(57, 255, 20),
                    Assert.IsType<SolidColorBrush>(handsFreeButton.Foreground).Color);
                handsFreeButton.IsChecked = true;
                Assert.Equal(Color.FromRgb(244, 67, 54),
                    Assert.IsType<SolidColorBrush>(handsFreeButton.Foreground).Color);
                handsFreeButton.IsChecked = false;
                Assert.IsType<WpfPath>(recordingButton.Content);
                themeToggle.IsChecked = true;
                Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(microphoneIcon.Fill).Color);
                Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(sendButton.Foreground).Color);
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(recordingButton.Background).Color);
                Assert.Null(recordingButton.FocusVisualStyle);
                recordingButton.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                {
                    RoutedEvent = UIElement.MouseEnterEvent
                });
                Assert.Equal(Color.FromRgb(215, 215, 215), Assert.IsType<SolidColorBrush>(microphoneIcon.Fill).Color);
                recordingButton.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                {
                    RoutedEvent = UIElement.MouseLeaveEvent
                });
                themeToggle.IsChecked = false;
                Assert.Equal(Colors.Black, Assert.IsType<SolidColorBrush>(microphoneIcon.Fill).Color);
                Assert.Equal(Colors.Black, Assert.IsType<SolidColorBrush>(sendButton.Foreground).Color);
                recordingButton.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                {
                    RoutedEvent = UIElement.MouseEnterEvent
                });
                Assert.Equal(Color.FromRgb(48, 48, 48), Assert.IsType<SolidColorBrush>(microphoneIcon.Fill).Color);
                recordingButton.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                {
                    RoutedEvent = UIElement.MouseLeaveEvent
                });
                themeToggle.IsChecked = true;
                Assert.Equal(1, recordingActions.Children.IndexOf(stopSpeakingButton) - recordingActions.Children.IndexOf(recordingButton));
                Assert.Equal(1, recordingActions.Children.IndexOf(sendButton) - recordingActions.Children.IndexOf(stopSpeakingButton));
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(stopSpeakingButton.Background).Color);
                Assert.Null(stopSpeakingButton.FocusVisualStyle);
                Assert.Equal(Color.FromRgb(244, 67, 54),
                    Assert.IsType<SolidColorBrush>(stopSpeakingButton.Foreground).Color);
                var stopHoverTrigger = Assert.Single(stopSpeakingButton.Style.Triggers.OfType<Trigger>());
                Assert.Equal(UIElement.IsMouseOverProperty, stopHoverTrigger.Property);
                Assert.Equal(Color.FromRgb(255, 98, 88), Assert.IsType<SolidColorBrush>(
                    Assert.Single(stopHoverTrigger.Setters.OfType<Setter>()).Value).Color);
                Assert.False(stopSpeakingButton.IsEnabled);
                Assert.Equal(1, recordingActions.Children.IndexOf(recordingButton));
                Assert.Equal(3, recordingActions.Children.IndexOf(sendButton));
                Assert.Equal(220, visualizerPanel.Width);
                Assert.Equal(40, visualizerPanel.Height);
                Assert.Equal(3, Grid.GetRow(input));
                Assert.Equal(4, Grid.GetRow(bottomBar));
                Assert.Equal(0, Grid.GetRow(recordingActions));
                Assert.Equal(1, Grid.GetRow(visualizerPanel));
                Assert.Equal(1, Grid.GetColumn(visualizerPanel));
                Assert.Equal(1, Grid.GetRow(status));
                Assert.Equal(0, Grid.GetColumn(status));
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(sendButton.Background).Color);
                var sendHoverTrigger = Assert.Single(sendButton.Template.Triggers.OfType<Trigger>(), trigger =>
                    trigger.Property == UIElement.IsMouseOverProperty);
                var sendHoverForeground = Assert.IsType<DynamicResourceExtension>(
                    Assert.Single(sendHoverTrigger.Setters.OfType<Setter>()).Value);
                Assert.Equal("SendButtonHoverForegroundBrush", sendHoverForeground.ResourceKey);
                Assert.Equal(Color.FromRgb(184, 184, 184), Assert.IsType<SolidColorBrush>(
                    Application.Current.Resources[sendHoverForeground.ResourceKey]).Color);
                Assert.Equal(204, Assert.IsType<SolidColorBrush>(microphoneSelector.Background).Color.A);
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(voiceSelector.Background).Color);
                Assert.Equal(new Thickness(0), voiceSelector.BorderThickness);
                Assert.Equal(204, Assert.IsType<SolidColorBrush>(Application.Current.Resources["ButtonBackgroundBrush"]).Color.A);
                var voiceListTemplate = Assert.IsType<ControlTemplate>(voiceSelector.Template);
                var voiceListRoot = Assert.IsType<Border>(voiceListTemplate.LoadContent());
                var voiceScrollViewer = Assert.IsType<ScrollViewer>(voiceListRoot.Child);
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(voiceScrollViewer.Background).Color);
                Assert.Equal(ScrollBarVisibility.Auto, ScrollViewer.GetVerticalScrollBarVisibility(voiceScrollViewer));
                var scrollBarStyle = Assert.IsType<Style>(Application.Current.Resources[typeof(ScrollBar)]);
                var scrollBarBorderThickness = Assert.Single(scrollBarStyle.Setters.OfType<Setter>(), setter =>
                    setter.Property == Control.BorderThicknessProperty);
                Assert.Equal(new Thickness(0), scrollBarBorderThickness.Value);
                var scrollBarTemplateSetter = Assert.Single(scrollBarStyle.Setters.OfType<Setter>(), setter =>
                    setter.Property == Control.TemplateProperty);
                var scrollBarTemplate = Assert.IsType<ControlTemplate>(scrollBarTemplateSetter.Value);
                var scrollBarRoot = Assert.IsType<Grid>(scrollBarTemplate.LoadContent());
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(scrollBarRoot.Background).Color);
                Assert.Null(window.GetType().GetField("AudioLevelPanel", BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.Null(window.GetType().GetField("AudioLevelBar", BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.Null(window.GetType().GetField("AudioLevelText", BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.Equal(0, Grid.GetRow(ufoViewport));
                Assert.Equal(0, Grid.GetColumn(ufoViewport));
                Assert.Equal(HorizontalAlignment.Center, ufoViewport.HorizontalAlignment);
                Assert.Equal(150, ufoViewport.Width);
                Assert.Equal(100, ufoViewport.Height);
                var ufoHeaderGrid = Assert.IsType<Grid>(ufoViewport.Parent);
                Assert.Equal(3, ufoHeaderGrid.ColumnDefinitions.Count);
                Assert.Equal(GridLength.Auto, ufoHeaderGrid.ColumnDefinitions[0].Width);
                Assert.Equal(new GridLength(1, GridUnitType.Star), ufoHeaderGrid.ColumnDefinitions[1].Width);
                Assert.Equal(GridLength.Auto, ufoHeaderGrid.ColumnDefinitions[2].Width);
                var ufoCamera = Assert.IsType<OrthographicCamera>(ufoViewport.Camera);
                Assert.Equal(4, ufoCamera.Width);
                Assert.True(ufoCamera.Width > 2 * 1.105 * 1.25);
                Assert.Single(ufoViewport.Children);
                var ufoScene = Assert.IsType<Model3DGroup>(Assert.IsType<ModelVisual3D>(ufoViewport.Children[0]).Content);
                var ufoCraft = Assert.IsType<Model3DGroup>(ufoScene.Children[^1]);
                var craftTransform = Assert.IsType<Transform3DGroup>(ufoCraft.Transform);
                Assert.Equal(1.25, Assert.IsType<ScaleTransform3D>(craftTransform.Children[0]).ScaleX);
                Assert.IsType<RotateTransform3D>(craftTransform.Children[1]);
                var glowColors = ufoCraft.Children.OfType<GeometryModel3D>()
                    .SelectMany(model => (model.Material as MaterialGroup)?.Children.OfType<EmissiveMaterial>() ?? [])
                    .Select(emissive => Assert.IsType<SolidColorBrush>(emissive.Brush).Color)
                    .ToList();
                Assert.Contains(Color.FromRgb(124, 255, 0), glowColors);
                Assert.Contains(Color.FromArgb(55, 124, 255, 0), glowColors);
                var ufoRotation = Assert.IsType<AxisAngleRotation3D>(
                    window.GetType().GetField("_ufoRotation", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window));
                Assert.Equal(new Vector3D(0, 1, 0), ufoRotation.Axis);
                spinUfo.Invoke(window, [null, EventArgs.Empty]);
                Assert.Equal(2.4, ufoRotation.Angle, 3);
                var visualizerHeights = Assert.IsAssignableFrom<IList<double>>(visualizerBars.ItemsSource);
                Assert.Equal(20, visualizerHeights.Count);
                Assert.Equal("READY", visualizerStatus.Text);
                var visualizerBar = Assert.IsType<WpfRectangle>(visualizerBars.ItemTemplate.LoadContent());
                Assert.Equal(Color.FromRgb(57, 255, 20),
                    Assert.IsType<SolidColorBrush>(visualizerBar.Fill).Color);
                drawVisualizer.Invoke(window, [0.75f]);
                Assert.Contains(visualizerHeights, height => height > 2);
                Assert.Equal(Color.FromRgb(42, 42, 42),
                    Assert.IsType<SolidColorBrush>(Application.Current.Resources["SurfaceBrush"]).Color);
                Assert.Equal(Color.FromRgb(48, 48, 48),
                    Assert.IsType<SolidColorBrush>(Application.Current.Resources["ConversationEntryBrush"]).Color);
                var replyTemplate = Assert.IsType<Border>(conversationItems.ItemTemplate.LoadContent());
                var replyLayout = Assert.IsType<Grid>(replyTemplate.Child);
                var replayButton = Assert.IsType<Button>(replyLayout.Children[1]);
                Assert.Equal(1, Grid.GetColumn(replayButton));
                var playIcon = Assert.IsType<WpfPath>(replayButton.Content);
                Assert.Equal(Color.FromRgb(0, 230, 118), Assert.IsType<SolidColorBrush>(playIcon.Fill).Color);
                Assert.Null(window.GetType().GetField("PlayRecordingButton", BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.Null(window.GetType().GetField("DiscardRecordingButton", BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.Null(window.GetType().GetField("TranscribeRecordingButton", BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.Null(window.GetType().GetField("TranscriptionSelector", BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.Null(window.GetType().GetField("DownloadWhisperModelButton", BindingFlags.Instance | BindingFlags.NonPublic));
                modelSelector.ItemsSource = new[] { "qwen3:8b" };
                modelSelector.SelectedIndex = 0;
                updateModelControls.Invoke(window, [null]);
                Assert.True(modelSelector.IsEnabled);
                Assert.True(refreshModelsButton.IsEnabled);
                speechEngineSelector.SelectedItem = PiperSpeechService.EngineName;

                setRecordingState.Invoke(window, [true]);

                Assert.Equal(Colors.Red, Assert.IsType<SolidColorBrush>(microphoneIcon.Fill).Color);
                Assert.Equal("Stop recording", recordingButton.ToolTip);
                Assert.True(recordingButton.IsEnabled);
                Assert.False(modelSelector.IsEnabled);
                Assert.False(refreshModelsButton.IsEnabled);
                Assert.False(speechEngineSelector.IsEnabled);
                Assert.False(voiceSelector.IsEnabled);

                setBusyState.Invoke(window, [true]);
                Assert.False(recordingButton.IsEnabled);
                Assert.False(modelSelector.IsEnabled);
                Assert.False(refreshModelsButton.IsEnabled);
                setRecordingState.Invoke(window, [false]);
                setBusyState.Invoke(window, [false]);

                Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(microphoneIcon.Fill).Color);
                Assert.Equal("Start recording", recordingButton.ToolTip);
                Assert.True(input.IsEnabled);
                Assert.True(modelSelector.IsEnabled);
                Assert.True(speechEngineSelector.IsEnabled);
                Assert.True(voiceSelector.IsEnabled);
                speechEngineSelector.SelectedItem = WindowsSpeechService.EngineName;

                var source = new HwndSource(new HwndSourceParameters());
                try
                {
                    var keyEvent = CreateKeyEvent(source, Key.Enter);

                    input.RaiseEvent(keyEvent);

                    Assert.True(keyEvent.Handled);
                    Assert.Equal("Say something or type a message first.", status.Text);
                    Assert.Empty(input.Text);
                }
                finally
                {
                    source.Dispose();
                }

                themeToggle.IsChecked = false;
                window.Close();
                Assert.False(store.Load().IsDarkMode);

                Application.Current.Resources["WindowBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(23, 26, 33));
                Application.Current.Resources["SurfaceBrush"] = new SolidColorBrush(Color.FromRgb(42, 42, 42));
                window = new MainWindow(store);

                Assert.False(GetNamedControl<CheckBox>(window, "ThemeToggle").IsChecked);
                Assert.Equal(Color.FromRgb(247, 248, 250),
                    Assert.IsType<SolidColorBrush>(Application.Current.Resources["WindowBackgroundBrush"]).Color);
                Assert.Equal(Color.FromRgb(250, 250, 250),
                    Assert.IsType<SolidColorBrush>(Application.Current.Resources["SurfaceBrush"]).Color);
            }
            finally
            {
                window.Close();
                application.Shutdown();
                Directory.Delete(directory, true);
            }
        });
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static T GetNamedControl<T>(Window window, string name) where T : class
    {
        var field = window.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        return Assert.IsType<T>(field?.GetValue(window));
    }

    private static KeyEventArgs CreateKeyEvent(PresentationSource source, Key key) =>
        new(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
}