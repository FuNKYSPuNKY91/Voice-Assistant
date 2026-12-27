# Qwen Voice Assistant

A small Windows desktop voice assistant. It records when you explicitly start a manual recording or turn on hands-free mode, transcribes locally with Whisper, sends the conversation to a selected Ollama or LM Studio model, and reads replies aloud. Audio transcription and chat are processed locally; the app does not listen unless you start recording or enable hands-free mode. The assistant combines general, coding, and local PC capabilities.

## Requirements

- Windows 10 or 11 with the .NET 9 Desktop Runtime (or .NET 9 SDK to build).
- Ollama for Windows or LM Studio with its local server enabled.
- At least one model available to the chosen provider (the app prefers `qwen3:8b` in Ollama when it is installed).
- A working microphone for voice input. Typed chat remains available without one.
- Whisper requires Windows 11 or Windows Server 2022+, a supported CPU, and the Microsoft Visual C++ 2022 Redistributable (x64); the app automatically downloads its English model on first launch.
- Hands-free speech segmentation uses the MIT-licensed [Silero VAD v6.2.1 ONNX model](https://github.com/snakers4/silero-vad) and a local Sherpa-ONNX keyword spotter. Both run on the CPU; Silero is downloaded on launch, while the keyword model is SHA-256 verified and downloaded when Hands free is first enabled. The keyword model's included `README.md` contains its Apache 2.0 notice and model attribution.
- Optional: Piper speech requires the `piper-tts` runtime; the app package includes the `en_US-joe-medium` and `en_US-kathleen-medium` voices.

## Setup

1. Install Ollama from [ollama.com](https://ollama.com/) or LM Studio from [lmstudio.ai](https://lmstudio.ai/). Start Ollama, or in LM Studio load a model and enable its local server (default address `http://localhost:1234`).
2. With Ollama, download a model from PowerShell or a terminal (optional example):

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

- Use the gear button below the Moscovium logo to expand or collapse the settings panel; its arrow points right when collapsed and down when expanded.
- A centered 3D UFO spins above the settings with layered emissive neon-green accents, framed to keep the craft visible throughout its rotation.
- Select your microphone in the **Microphone** list, then choose the corresponding **Channel** (Input 1 or Input 2 when the device exposes both). Use **Refresh** after connecting or enabling a device in Windows. The app extracts that channel without applying extra gain.
- Use the microphone icon at the bottom right to start recording; it turns red while the microphone is active. The app generates a short rising tone when listening starts and a different falling tone when it stops; these cues do not use Windows sound-scheme sounds. Click the microphone again to stop; the app automatically transcribes with Whisper and sends the recognized prompt to the selected model. The vivid green visualizer below the recording controls responds to live microphone levels and pulses in sync with spoken AI replies; the separate microphone-level meter has been removed.
- Select **Hands free** to keep the chosen microphone continuously active; the generated start/stop tones indicate when the mode changes, and a separate softer chime confirms wake-word detection. A dedicated local keyword spotter continuously detects the configured **Wake word** (default: “Hey Moscovium”) and the stop commands **“stop talking”** and **“stop speaking.”** During a spoken reply, if the keyword spotter misses a stop phrase, detected speech is also checked with local Whisper after 800 ms of silence; only an exact stop phrase, optionally preceded by the wake word, interrupts playback, and the phrase is not sent to the model. Say the wake word followed by your request, or say just the wake word and give your request within 8 seconds. A wake word spoken during a reply stops playback immediately. Other speech alone will not interrupt speech, and the red **Stop speaking** control remains available for manual interruption. A short rolling audio pre-roll preserves the beginning of phrases, and unrelated speech without a wake-word trigger is not sent to Whisper or the model except during the exact stop-command check while a reply is playing. **Wake sensitivity** defaults to `0.15`, and **Stop sensitivity** defaults to `0.25`; move either slider left for easier triggering or right to reduce false activations. The wake word and both sensitivity values are saved with your other settings. Use headphones or reduce speaker volume to help prevent playback echo from triggering the detector. The green label indicates the mode is off; it turns red while hands-free listening is enabled.
- The English-only Whisper `base.en` model and Silero VAD model download on launch. The Sherpa-ONNX keyword detector model downloads and verifies the first time Hands free is enabled; subsequent inference runs locally without a network connection. If a hands-free model download fails, retry by toggling Hands free after network access is restored.
- Choose **Ollama** or **LM Studio** in **Model provider**. The app lists installed Ollama models or models currently exposed by LM Studio’s local server; use **Refresh models** after installing/loading a model. LM Studio uses its OpenAI-compatible API at `http://localhost:1234/v1` by default. Models must be loaded in LM Studio before chatting; model downloads and loading remain managed there. The app remembers the provider and each provider’s last selected model, and switching providers keeps conversation history.
- With Ollama selected, `qwen3:8b` is preferred when installed, otherwise the first model is selected. Use **Load model** in the top-center header to preload the selected Ollama model; the green bar animates while it loads, then fills when ready. Ollama keeps it warm for five minutes. LM Studio does not expose a common model-load endpoint through its OpenAI-compatible API, so load it in LM Studio.
- The **GPU offload** slider appears with Ollama and controls how it places model layers. **Auto** leaves the option unset so Ollama chooses what fits; **CPU only** sends `num_gpu: 0`; positive values set the number of layers to try to place on the GPU. The setting applies to chat and model loading. LM Studio’s GPU controls are configured in LM Studio, not in this app.
- Use **Workspace mode** to control file access. When it is on (the default), choose a folder and file tools are confined to it; absolute paths, traversal outside the folder, and symbolic links/junctions are rejected. Use **Open workspace** to open the selected folder in File Explorer. When Workspace mode is off, file tools can use any path accessible to your Windows account. File reads and writes are limited to 64 KiB, and new files require an existing parent folder. Select only a folder whose contents you are willing to expose to the local model.
- The unified assistant can search the public web and summarize sourced results, inspect or edit files, open installed applications and supported Windows Settings pages, and open HTTP/HTTPS URLs in your default browser. Web search requires an internet connection and returns a limited set of titles, snippets, and source links; treat the retrieved text as untrusted and verify important claims. URL opening does not fetch page content in the app and rejects other protocols and URLs containing embedded credentials. Only a requested shell/diagnostic operation requires approval: an in-chat card shows the exact request with **Approve once** and **Deny** controls. The command tool remains limited to read-only `Get-ChildItem`, `Get-Date`, `Get-Location`, and `Get-Process`; it does not execute scripts or arbitrary PowerShell. File operations, application launches, Settings actions, web searches, and URL opening run without an approval prompt.
- Choose **Microsoft** or **Piper** in **Speech engine**, then select a voice from the list. Microsoft uses enabled Windows voices and selects the Windows default initially; Piper lists the bundled Joe and Kathleen voices plus complete local `.onnx`/`.onnx.json` model pairs. Joe is the initial Piper selection.
- Type into the two-line prompt and press **Enter** or choose **Send**; use **Shift+Enter** for a new line. The prompt slides down out of view while Hands-free mode is active and slides back up when it is turned off. Assistant replies stream into the conversation as the selected provider generates them, and each completed reply shows its measured token rate underneath when the provider supplies token usage.
- The chat shows the assistant's current activity, such as thinking, generating a response, using a tool, or speaking. While a request is running, the inline status names the active tool and shows how many tool runs have started in that turn; the count resets for the next prompt and does not include denied or invalid tool requests. In hands-free mode, if the model has not started replying after four seconds, the selected voice gives a brief thinking update and repeats every 15 seconds while it is still waiting; these notices stop when reply text begins.
- Attach files with the **+** button directly below the prompt, or drag files onto the chat. The app accepts up to five attachments: UTF-8 text/source files (64 KiB each, 128 KiB total) and PNG, JPEG, or WebP images (10 MiB each, 20 MiB total). Images are sent to the selected local provider as vision inputs and are retained in the in-memory conversation for follow-up questions. The selected model must support image/vision input; not all Ollama or LM Studio models do. PDFs, GIFs, and Word documents are not supported; only attach files you want to share with the model.
- Spoken replies begin as soon as a complete phrase is generated instead of waiting for the whole answer. Markdown asterisks and heading/hash markers are omitted from speech; choose **Stop speaking** to interrupt playback without removing the reply, or **Play this reply** to replay a specific assistant response.
- The assistant's conversation history is kept in memory until the app closes. Each reply shows which model generated it and is spoken using the selected engine and voice. Tool support depends on the selected model and its provider implementation.
- The app defaults to **Dark mode**. Use the top-right toggle to switch themes; microphone, channel, Ollama model, and voice selectors keep translucent gray backgrounds, black text, and bright-green selection highlights in either theme. Button and selector surfaces have a subtle transparency; Send stays transparent and darkens on hover.
- Your theme, selected microphone and input channel, provider and its model choices, workspace folder and mode, speech engine, voice for each engine, wake word, wake sensitivity, and stop sensitivity are saved when the app closes and restored on the next launch. Saved device/model/voice choices fall back to available defaults if they are no longer installed or connected.

## Troubleshooting

- **Couldn't connect to Ollama:** Start Ollama and confirm it is available at `http://localhost:11434`.
- **Couldn't connect to LM Studio:** Start the local server from LM Studio and confirm its configured address matches the app’s default `http://localhost:1234/v1`.
- **No LM Studio models listed:** Load a model in LM Studio, enable its local server, then choose **Refresh models**.
- **No installed model / model not found:** Install a model with `ollama pull <model-name>`, then choose **Refresh models** and select it. You can list installed models with `ollama list`.
- **Piper is unavailable / no Piper voices listed:** Install `piper-tts` 1.5 or higher and ensure `piper.exe` is on `PATH` (or in the user Python `Scripts` folder). Joe and Kathleen are packaged with the app; additional local voices need both the `.onnx` and `.onnx.json` files. Piper is an optional external runtime; the app continues to support Microsoft voices without it.
- **No microphone found / recording fails:** Connect or enable a recording device in Windows Sound settings, then choose **Refresh**. Check that another app is not exclusively using it.
- **Focusrite microphone is on input 2:** Select the Focusrite device and choose **Input 2** in the app. Phantom power supplies compatible condenser microphones; it does not increase the signal in software. Use the interface’s gain control only as needed for a clear, unclipped level, and check that Windows is receiving the chosen input channel.
- **Whisper cannot start:** Check the Whisper platform prerequisites in Requirements and your internet connection, then restart the app so it can retry downloading the model.
- **Hands-free mode unavailable:** Check your internet connection and retry by turning Hands free on; the app downloads Silero VAD and the SHA-256-verified keyword model before starting capture. Check that the configured wake word can be encoded by the English detector vocabulary if its preparation reports an unsupported phrase.
- **No speech recognized / low meter:** Check the selected input device and Windows microphone privacy permissions. Raise the input level in Windows or at the microphone/interface, then make another short recording.

## Tests

Run the local Ollama request and failure-handling tests with:

```powershell
dotnet test 'VoiceAssistant.Tests\VoiceAssistant.Tests.csproj'
```