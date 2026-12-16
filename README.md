# Qwen Voice Assistant

A small Windows desktop voice assistant. It records when you explicitly start a manual recording or turn on hands-free mode, transcribes locally with Whisper, sends the conversation to a selected Ollama model, and reads replies aloud. Audio transcription and chat are processed locally; the app does not listen unless you start recording or enable hands-free mode, and it does not automate your PC.

## Requirements

- Windows 10 or 11 with the .NET 9 Desktop Runtime (or .NET 9 SDK to build).
- Ollama for Windows.
- At least one model downloaded in Ollama (the app prefers `qwen3:8b` when it is installed).
- A working microphone for voice input. Typed chat remains available without one.
- Whisper requires Windows 11 or Windows Server 2022+, a supported CPU, and the Microsoft Visual C++ 2022 Redistributable (x64); the app automatically downloads its English model on first launch.
- Optional: Piper speech requires the `piper-tts` runtime; the app package includes the `en_US-joe-medium` and `en_US-kathleen-medium` voices.

## Setup

1. Install Ollama from [ollama.com](https://ollama.com/) and start it.
2. Download a model from PowerShell or a terminal (optional example):

   ```powershell
   ollama pull qwen3:8b
   ```

3. Open `Voice Assistant.slnx` in Rider or Visual Studio and run the `VoiceAssistant` project. The app automatically downloads the English Whisper model if it is not already present. Alternatively, build from the project directory:

   ```powershell
   dotnet build 'Voice Assistant.slnx'
   ```

### Optional Piper voices

The requested [`rhasspy/piper`](https://github.com/rhasspy/piper) repository is archived; development moved to [`OHF-Voice/piper1-gpl`](https://github.com/OHF-Voice/piper1-gpl). The app includes the Joe and Kathleen English voices (about 120 MiB total), so they are available without downloading voice models on launch. Their model cards and attribution details ship with the app; Kathleen is fine-tuned from the CC BY 4.0 Hi-Fi TTS reader-92 base.

To enable playback, install Piper 1.5 or higher from PowerShell:

```powershell
py -m pip install --user piper-tts
```

Choose **Piper** in **Speech engine** and select Joe or Kathleen after installing the runtime. To add other voices, put each `.onnx` model, matching `.onnx.json`, and its `MODEL_CARD` in `%LOCALAPPDATA%\VoiceAssistant\Piper\voices`, then choose **Refresh voices**. Review the model card and training-base licenses before use. HFC male and female models can be added to that folder, but are not bundled or fetched automatically; their `CC BY-NC-SA 4.0` license restricts use to non-commercial purposes and requires share-alike terms.

## Use

- A centered 3D UFO spins above the settings with layered emissive neon-green accents, framed to keep the craft visible throughout its rotation.
- Select your microphone in the **Microphone** list, then choose the corresponding **Channel** (Input 1 or Input 2 when the device exposes both). Use **Refresh** after connecting or enabling a device in Windows. The app extracts that channel without applying extra gain.
- Use the microphone icon at the bottom right to start recording; it turns red while the microphone is active. Click it again to stop; the app automatically transcribes with Whisper and sends the recognized prompt to Ollama. The vivid green visualizer below the recording controls responds to live microphone levels and pulses in sync with spoken AI replies; the separate microphone-level meter has been removed.
- Select **Hands free** to keep the chosen microphone active, automatically transcribe after a short pause, and send each spoken turn. Speak while a reply is playing to interrupt it and start a new turn; the existing red **Stop speaking** control remains available too. Use headphones or keep speaker volume low to reduce playback echo triggering voice detection. The green label indicates the mode is off; it turns red while hands-free listening is enabled.
- The English-only Whisper `base.en` model is downloaded once to the app's local data folder on launch; subsequent transcription runs locally without a network connection. Voice recording becomes available after the download completes.
- Choose an installed model in the **Ollama model** dropdown. The app lists models available on this PC at startup; choose **Refresh models** after pulling another model. It selects `qwen3:8b` by default when installed, otherwise the first available model. Switching models keeps the current conversation history.
- Choose **Microsoft** or **Piper** in **Speech engine**, then select a voice from the list. Microsoft uses enabled Windows voices and selects the Windows default initially; Piper lists the bundled Joe and Kathleen voices plus complete local `.onnx`/`.onnx.json` model pairs. Joe is the initial Piper selection.
- Type into the larger multiline message box and press **Enter** or choose **Send**. Use **Shift+Enter** to insert a new line; longer prompts can scroll inside the box.
- Conversation history is kept in memory until the app closes. Each assistant reply shows which Ollama model generated it and is spoken using the selected engine and voice; choose **Stop speaking** to interrupt playback without removing the reply, or **Play this reply** to replay a specific assistant response.
- The app defaults to **Dark mode**. Use the top-right toggle to switch themes; microphone, channel, Ollama model, and voice selectors keep translucent gray backgrounds, black text, and bright-green selection highlights in either theme. Button and selector surfaces have a subtle transparency; Send stays transparent and darkens on hover.
- Your theme, selected microphone and input channel, Ollama model, speech engine, and voice for each engine are saved when the app closes and restored on the next launch. Saved device/model/voice choices fall back to available defaults if they are no longer installed or connected.

## Troubleshooting

- **Couldn't connect to Ollama:** Start Ollama and confirm it is available at `http://localhost:11434`.
- **No installed model / model not found:** Install a model with `ollama pull <model-name>`, then choose **Refresh models** and select it. You can list installed models with `ollama list`.
- **Piper is unavailable / no Piper voices listed:** Install `piper-tts` 1.5 or higher and ensure `piper.exe` is on `PATH` (or in the user Python `Scripts` folder). Joe and Kathleen are packaged with the app; additional local voices need both the `.onnx` and `.onnx.json` files. Piper is an optional external runtime; the app continues to support Microsoft voices without it.
- **No microphone found / recording fails:** Connect or enable a recording device in Windows Sound settings, then choose **Refresh**. Check that another app is not exclusively using it.
- **Focusrite microphone is on input 2:** Select the Focusrite device and choose **Input 2** in the app. Phantom power supplies compatible condenser microphones; it does not increase the signal in software. Use the interface’s gain control only as needed for a clear, unclipped level, and check that Windows is receiving the chosen input channel.
- **Whisper cannot start:** Check the Whisper platform prerequisites in Requirements and your internet connection, then restart the app so it can retry downloading the model.
- **No speech recognized / low meter:** Check the selected input device and Windows microphone privacy permissions. Raise the input level in Windows or at the microphone/interface, then make another short recording.

## Tests

Run the local Ollama request and failure-handling tests with:

```powershell
dotnet test 'VoiceAssistant.Tests\VoiceAssistant.Tests.csproj'
```