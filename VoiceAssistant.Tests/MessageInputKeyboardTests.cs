using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using VoiceAssistant;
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
            var window = new MainWindow();
            try
            {
                var input = GetNamedControl<TextBox>(window, "MessageInput");
                var recordingButton = GetNamedControl<Button>(window, "StartRecordingButton");
                var microphoneIcon = GetNamedControl<WpfPath>(window, "RecordingMicrophoneIcon");
                var stopSpeakingButton = GetNamedControl<Button>(window, "StopSpeakingButton");
                var sendButton = GetNamedControl<Button>(window, "SendButton");
                var recordingActions = GetNamedControl<StackPanel>(window, "RecordingActions");
                var audioLevelPanel = GetNamedControl<DockPanel>(window, "AudioLevelPanel");
                var bottomBar = GetNamedControl<Grid>(window, "BottomBar");
                var conversationItems = GetNamedControl<ItemsControl>(window, "ConversationItems");
                var modelSelector = GetNamedControl<ComboBox>(window, "ModelSelector");
                var refreshModelsButton = GetNamedControl<Button>(window, "RefreshModelsButton");
                var status = GetNamedControl<TextBlock>(window, "StatusText");
                var setRecordingState = window.GetType().GetMethod("SetRecordingState", BindingFlags.Instance | BindingFlags.NonPublic)
                                        ?? throw new InvalidOperationException("Recording state method was not found.");
                var setBusyState = window.GetType().GetMethod("SetBusyState", BindingFlags.Instance | BindingFlags.NonPublic)
                                   ?? throw new InvalidOperationException("Busy state method was not found.");
                var updateModelControls = window.GetType().GetMethod("UpdateModelControls", BindingFlags.Instance | BindingFlags.NonPublic)
                                          ?? throw new InvalidOperationException("Model control state method was not found.");

                Assert.True(input.MinHeight >= 100);
                Assert.True(input.AcceptsReturn);
                Assert.Equal(VerticalAlignment.Top, input.VerticalContentAlignment);
                Assert.Equal(Color.FromRgb(34, 34, 34), Assert.IsType<SolidColorBrush>(input.Background).Color);
                Assert.Equal(Color.FromRgb(0, 255, 0), Assert.IsType<SolidColorBrush>(input.SelectionBrush).Color);
                Assert.Equal(Color.FromRgb(0, 255, 0), Assert.IsType<SolidColorBrush>(input.CaretBrush).Color);
                Assert.Null(input.FocusVisualStyle);
                Assert.IsType<WpfPath>(recordingButton.Content);
                Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(microphoneIcon.Fill).Color);
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(recordingButton.Background).Color);
                Assert.Null(recordingButton.FocusVisualStyle);
                Assert.Equal(1, recordingActions.Children.IndexOf(stopSpeakingButton) - recordingActions.Children.IndexOf(recordingButton));
                Assert.Equal(1, recordingActions.Children.IndexOf(sendButton) - recordingActions.Children.IndexOf(stopSpeakingButton));
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(stopSpeakingButton.Background).Color);
                Assert.Null(stopSpeakingButton.FocusVisualStyle);
                Assert.Equal(Color.FromRgb(244, 67, 54),
                    Assert.IsType<SolidColorBrush>(Assert.IsType<WpfRectangle>(stopSpeakingButton.Content).Fill).Color);
                Assert.False(stopSpeakingButton.IsEnabled);
                Assert.Equal(HorizontalAlignment.Right, audioLevelPanel.HorizontalAlignment);
                Assert.Equal(6, Grid.GetRow(bottomBar));
                Assert.Equal(0, Grid.GetRow(recordingActions));
                Assert.Equal(1, Grid.GetRow(audioLevelPanel));
                Assert.Equal(1, Grid.GetColumn(audioLevelPanel));
                Assert.Equal(1, Grid.GetRow(status));
                Assert.Equal(0, Grid.GetColumn(status));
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

                setRecordingState.Invoke(window, [true]);

                Assert.Equal(Colors.Red, Assert.IsType<SolidColorBrush>(microphoneIcon.Fill).Color);
                Assert.Equal("Stop recording", recordingButton.ToolTip);
                Assert.True(recordingButton.IsEnabled);
                Assert.False(modelSelector.IsEnabled);
                Assert.False(refreshModelsButton.IsEnabled);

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
            }
            finally
            {
                window.Close();
                application.Shutdown();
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