using System.IO;
using NAudio.Wave;
using VoiceAssistant.Models;

namespace VoiceAssistant.Services;

public sealed class MicrophoneCaptureService : IDisposable
{
    private WaveInEvent? _waveIn;
    private PcmRecordingBuffer? _buffer;
    private TaskCompletionSource<Exception?>? _recordingStopped;
    private Exception? _captureFailure;
    private int _captureChannelCount;
    private int _selectedChannelNumber;

    public static IReadOnlyList<MicrophoneDevice> GetInputDevices()
    {
        var devices = new List<MicrophoneDevice>();
        for (var index = 0; index < WaveIn.DeviceCount; index++)
        {
            var capabilities = WaveIn.GetCapabilities(index);
            devices.Add(new MicrophoneDevice(index, capabilities.ProductName, Math.Max(1, capabilities.Channels)));
        }

        return devices;
    }

    public bool IsRecording => _waveIn is not null;

    public event Action<float>? InputLevelChanged;
    public event Action<byte[]>? SelectedChannelAudioAvailable;

    public void ClearRecordingBuffer()
    {
        _buffer?.Clear();
    }

    public void RetainRecentRecordingAudio(TimeSpan duration)
    {
        if (_buffer is null)
        {
            return;
        }

        var channelCount = _captureChannelCount;
        var bytesToRetain = Math.Max(0, (int)(duration.TotalSeconds * 16000 * sizeof(short) * channelCount));
        _buffer.RetainLast(bytesToRetain, sizeof(short) * channelCount);
    }

    public void StartRecording(int deviceNumber, int channelNumber)
    {
        if (IsRecording)
        {
            throw new InvalidOperationException("A microphone recording is already in progress.");
        }

        var channelCount = Math.Max(1, WaveIn.GetCapabilities(deviceNumber).Channels);
        if (channelNumber < 1 || channelNumber > channelCount)
        {
            throw new InvalidOperationException($"Input {channelNumber} is not available on this microphone.");
        }

        _buffer = new PcmRecordingBuffer();
        _recordingStopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _captureFailure = null;
        _captureChannelCount = channelCount;
        _selectedChannelNumber = channelNumber;
        _waveIn = new WaveInEvent
        {
            DeviceNumber = deviceNumber,
            WaveFormat = new WaveFormat(16000, 16, channelCount)
        };
        _waveIn.DataAvailable += OnDataAvailable;
        _waveIn.RecordingStopped += OnRecordingStopped;

        try
        {
            _waveIn.StartRecording();
        }
        catch
        {
            Cleanup();
            throw;
        }
    }

    public async Task<byte[]> StopRecordingAsync()
    {
        var waveIn = _waveIn ?? throw new InvalidOperationException("No microphone recording is in progress.");
        var recordingStopped = _recordingStopped!.Task;

        try
        {
            waveIn.StopRecording();
            var stopError = await recordingStopped;
            if (stopError is not null)
            {
                throw new InvalidOperationException("The microphone stopped with an error.", stopError);
            }

            if (_captureFailure is not null)
            {
                throw new InvalidOperationException("Could not save microphone audio.", _captureFailure);
            }

            return CreateSpeechWave(_buffer!.TakeSegment());
        }
        finally
        {
            Cleanup();
        }
    }

    public byte[] CaptureRecordingSegment()
    {
        if (_waveIn is null || _buffer is null)
        {
            throw new InvalidOperationException("No microphone recording is in progress.");
        }

        if (_captureFailure is not null)
        {
            throw new InvalidOperationException("Could not capture microphone audio.", _captureFailure);
        }

        return CreateSpeechWave(_buffer.TakeSegment());
    }

    public void Dispose() => Cleanup();

    private void OnDataAvailable(object? sender, WaveInEventArgs eventArgs)
    {
        try
        {
            _buffer?.Append(eventArgs.Buffer, 0, eventArgs.BytesRecorded);
            var level = PcmAudioLevelCalculator.CalculateRmsPercent(
                eventArgs.Buffer.AsSpan(0, eventArgs.BytesRecorded),
                _captureChannelCount,
                _selectedChannelNumber);
            InputLevelChanged?.Invoke(level);
            if (SelectedChannelAudioAvailable is { } audioAvailable)
            {
                var inputAudio = eventArgs.Buffer.AsSpan(0, eventArgs.BytesRecorded).ToArray();
                audioAvailable(PcmChannelExtractor.ExtractChannel(
                    [inputAudio], _captureChannelCount, _selectedChannelNumber));
            }
        }
        catch (Exception exception)
        {
            _captureFailure = exception;
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs eventArgs) =>
        _recordingStopped?.TrySetResult(eventArgs.Exception);

    private void Cleanup()
    {
        if (_waveIn is not null)
        {
            _waveIn.DataAvailable -= OnDataAvailable;
            _waveIn.RecordingStopped -= OnRecordingStopped;
            _waveIn.Dispose();
            _waveIn = null;
        }

        _buffer?.Dispose();
        _buffer = null;
        _recordingStopped = null;
        _captureChannelCount = 0;
        _selectedChannelNumber = 0;
    }

    private byte[] CreateSpeechWave(byte[] rawAudio)
    {
        var selectedChannelAudio = PcmChannelExtractor.ExtractChannel([rawAudio], _captureChannelCount, _selectedChannelNumber);
        using var output = new MemoryStream();
        using (var writer = new WaveFileWriter(output, new WaveFormat(16000, 16, 1)))
        {
            writer.Write(selectedChannelAudio, 0, selectedChannelAudio.Length);
        }

        return output.ToArray();
    }
}