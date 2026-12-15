using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using VoiceAssistant;
using Xunit;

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
                Assert.Equal("Start recording", recordingButton.Content);
                modelSelector.ItemsSource = new[] { "qwen3:8b" };
                modelSelector.SelectedIndex = 0;
                updateModelControls.Invoke(window, [null]);
                Assert.True(modelSelector.IsEnabled);
                Assert.True(refreshModelsButton.IsEnabled);

                setRecordingState.Invoke(window, [true]);

                Assert.Equal("Stop recording", recordingButton.Content);
                Assert.True(recordingButton.IsEnabled);
                Assert.False(modelSelector.IsEnabled);
                Assert.False(refreshModelsButton.IsEnabled);

                setBusyState.Invoke(window, [true]);
                Assert.False(recordingButton.IsEnabled);
                Assert.False(modelSelector.IsEnabled);
                Assert.False(refreshModelsButton.IsEnabled);
                setRecordingState.Invoke(window, [false]);
                setBusyState.Invoke(window, [false]);

                Assert.Equal("Start recording", recordingButton.Content);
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