# Qwen Voice Assistant

A small Windows desktop voice assistant. It records only while you explicitly start a microphone recording, lets you review the recording, and transcribes with Windows speech recognition or local Whisper before sending the conversation to a selected Ollama model. Audio transcription and chat are processed locally; the app does not include always-on listening or PC automation.

## Requirements

- Windows 10 or 11 with the .NET 9 Desktop Runtime (or .NET 9 SDK to build).
- Ollama for Windows.
- At least one model downloaded in Ollama (the app prefers `qwen3:8b` when it is installed).
- A working microphone for voice input. Typed chat remains available without one.
- Windows speech recognition requires an installed English Windows speech recognizer. Whisper is optional and requires Windows 11 or Windows Server 2022+, a supported CPU, and the Microsoft Visual C++ 2022 Redistributable (x64); the app can download the English Whisper model on request.

## Setup

1. Install Ollama from [ollama.com](https://ollama.com/) and start it.
2. Download a model from PowerShell or a terminal (optional example):

   ```powershell
   ollama pull qwen3:8b
   ```

3. If using Windows speech recognition, install an English speech language in **Windows Settings > Time & language > Speech**, then restart the app. Whisper can be used instead by downloading its model from the app.
4. Open `Voice Assistant.slnx` in Rider or Visual Studio and run the `VoiceAssistant` project. Alternatively, build from the project directory:

   ```powershell
   dotnet build 'Voice Assistant.slnx'
   ```

## Use

- Select your microphone in the **Microphone** list, then choose the corresponding **Channel** (Input 1 or Input 2 when the device exposes both). Use **Refresh** after connecting or enabling a device in Windows. The app extracts that channel without applying extra gain.
- Watch the **Mic level** meter while speaking to check that the selected input is receiving audio. Stop the recording to reveal **Play preview**, **Discard**, and **Transcribe & send**; listen to the clip before sending it.
- Choose **Windows speech recognition** or **Whisper (local)** in **Speech recognition**. To use Whisper for the first time, choose **Download Whisper model**; the English-only `base.en` model is downloaded once to the app's local data folder, and subsequent transcription runs locally without a network connection.
- Choose an installed model in the **Ollama model** dropdown. The app lists models available on this PC at startup; choose **Refresh models** after pulling another model. It selects `qwen3:8b` by default when installed, otherwise the first available model. Switching models keeps the current conversation history.
- Choose an installed voice in the **Microsoft voice** list; the Windows default voice is selected initially. The list includes enabled voices exposed to Windows speech synthesis.
- Choose **Start recording**, speak, then choose **Stop recording** on the same button. The app transcribes the recording and sends it to the local model.
- Type into the larger multiline message box and press **Enter** or choose **Send**. Use **Shift+Enter** to insert a new line; longer prompts can scroll inside the box.
- Conversation history is kept in memory until the app closes. Each assistant reply shows which Ollama model generated it and is spoken using the selected Windows speech voice (the default voice is selected initially); choose **Stop speaking** to interrupt playback without removing the reply, or **Play this reply** to replay a specific assistant response.
- The app starts in **Dark mode**. Use the top-right toggle to switch themes; microphone, channel, Ollama model, and voice selectors keep gray backgrounds, black text, and bright-green selection highlights in either theme.

## Troubleshooting

- **Couldn't connect to Ollama:** Start Ollama and confirm it is available at `http://localhost:11434`.
- **No installed model / model not found:** Install a model with `ollama pull <model-name>`, then choose **Refresh models** and select it. You can list installed models with `ollama list`.
- **No microphone found / recording fails:** Connect or enable a recording device in Windows Sound settings, then choose **Refresh**. Check that another app is not exclusively using it.
- **Focusrite microphone is on input 2:** Select the Focusrite device and choose **Input 2** in the app. Phantom power supplies compatible condenser microphones; it does not increase the signal in software. Use the interface’s gain control only as needed for a clear, unclipped level, and check that Windows is receiving the chosen input channel.
- **No English speech recognizer:** Install English speech recognition from Windows language/speech settings, or choose Whisper (local) and download its model. You can still use typed messages.
- **Whisper cannot start:** Check the Whisper platform prerequisites in Requirements, then choose **Download Whisper model** and retry.
- **No speech recognized / low meter:** Check the selected input device and Windows microphone privacy permissions. Raise the input level in Windows or at the microphone/interface, then record another preview.

## Tests

Run the local Ollama request and failure-handling tests with:

```powershell
dotnet test 'VoiceAssistant.Tests\VoiceAssistant.Tests.csproj'
```