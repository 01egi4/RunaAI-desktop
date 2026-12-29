# RunaAI Desktop

Free Latvian speech-to-text for Windows, with free local engines and optional cloud providers. It is the desktop companion of the RunaAI Android app.

Record from the microphone, or import audio or video files. Local transcription stays on your computer and works offline. If you choose a cloud engine, the selected audio is sent directly to that provider using your API key; provider usage may cost money.

## Features

- **Record** from any microphone, with a live timer and input level meter.
- **Import audio or video** using the Import button, Ctrl+O or drag-and-drop.
  - Audio formats: MP3, M4A, WAV, AAC, WMA, FLAC, AMR, AIFF and others.
  - Video formats: MP4, MOV, MKV, AVI, WMV, WebM, 3GP, MPEG-TS and others.
  - For videos, only the sound track is kept, stored as compact M4A. The video itself is never copied.
- **Play** recordings with a clickable waveform and ±10/30 s skip buttons.
- **Transcribe** manually with a button.
  - The progress bar shows elapsed time, and a Cancel button stops the job at any moment.
  - You can run the transcription again with a different engine.
  - Each transcript shows which engine produced it.
- **Optional cloud transcription** with your own provider API key and billing account. RunaAI asks before each cloud transcription.
  - Keys are protected with Windows DPAPI for the current Windows user.
  - Streaming engines stream the saved recording to the provider after you click Transcribe; the microphone is not sent to a cloud provider during recording.
- **Edit, copy, print/PDF, and export** to Word (.docx) or text (.txt).
- **Read aloud** using a Latvian Windows voice, if one is installed.
- **Manage recordings:**
  - Search, rename and multi-select.
  - Delete only the audio (keeping the transcript) or the whole recording.
  - Share the audio file.
- **CPU by default.** Whisper engines can optionally use a Vulkan GPU (Settings → Processor).

## Free offline speech engines

Pick an engine in **Settings → Speech engines**, or use the drop-down next to the **Transcribe** button. Each local engine is downloaded once, and every file is verified against its SHA-256 hash.

| Engine | Size | Speed* | Accuracy | Licence | Credit |
|---|---|---|---|---|---|
| **TinyASR · Latvian** (default for new installations) | ~37 MiB download | CPU, estimated until measured | Published Latvian FLEURS WER 6.8%, Common Voice 17 WER 6.2%; not directly compared with custom Whisper | Apache-2.0 | [Telegram / dkaraush](https://huggingface.co/TelegramMessenger/TinyASR) |
| **Whisper Large v3 · Latvian** | 848 MB | ~1.2 s per audio second | High accuracy | Apache-2.0 | [AI Lab IMCS, University of Latvia](https://huggingface.co/AiLab-IMCS-UL/whisper-large-v3-lv-late-cv19) |
| **Whisper Small · Latvian** | 465 MB | ~0.65 s per audio second | Good; can skip or repeat words | Apache-2.0 | [Raivis Dejus](https://huggingface.co/RaivisDejus/whisper-small-lv) |
| **NVIDIA Parakeet TDT 0.6B v3** | 640 MB | ~0.2 s per audio second | Draft quality for Latvian | CC-BY-4.0 | [NVIDIA](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3), via [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) |

\* Existing Whisper and Parakeet speeds measured on CPU with an Intel Core Ultra 7 165H. The app learns your computer's speed and uses it for progress estimates.

How each engine runs:

- **TinyASR** runs via its [native C API](https://github.com/dkaraush/tinyasr/tree/c2e03f26442ab2e4b9e14c3919a85eede2f86d84), with a pinned Lithuanian/Latvian INT4 pack (recognition explicitly uses Latvian) and Silero VAD. Audio remains entirely local. Existing selected engines and downloaded models are unchanged; new installs default to TinyASR.
- **Whisper engines** run through [whisper.cpp](https://github.com/ggml-org/whisper.cpp) using [Whisper.net](https://github.com/sandrohanea/whisper.net).
- **Parakeet** runs through [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx).
  - [Silero VAD](https://github.com/snakers4/silero-vad) (MIT) splits the audio into phrases.
  - This gives real progress, and Cancel takes effect between phrases.

## Optional cloud providers

Cloud models are optional and are not needed to use RunaAI's free offline engines. Configure your own key in **Settings → Cloud provider API keys**. The app sends requests directly to the provider; each cloud transcription requires confirmation, and the provider bills your account under its own pricing and terms. Check each provider's Latvian support, availability, privacy and retention policies before sending sensitive recordings.

| Provider | Available engines | Notes |
|---|---|---|
| **ElevenLabs** | Scribe v3 file transcription; Scribe v3 Live | Latvian-capable file and streaming endpoints. |
| **Microsoft Azure** | MAI-Transcribe-2 file transcription; MAI-Transcribe-2 Streaming | Requires your Azure Speech/Voice Live resource endpoints. Streaming is preview and only available in some regions. |
| **Google Gemini** | Gemini 3.5 Transcribe; Gemini 3.5 Transcribe Live | Latvian transcription through the Gemini API. RunaAI deletes the temporary Files API upload after transcription; if deletion fails, it displays a warning. Google states uploaded files are otherwise retained for up to 48 hours. |
| **OpenAI** | GPT Transcribe; GPT Live Transcribe; Whisper-1 (legacy) | OpenAI's hosted `whisper-1` endpoint is scheduled for retirement on February 26, 2027. OpenAI does not offer a separate hosted Whisper Large v3 endpoint; the offline Latvian-fine-tuned Large model remains available. |
| **AssemblyAI** | Universal-2 file transcription | Latvian is available for prerecorded audio; Latvian streaming is not offered. |

### Why not other local options?

- No free local LLM currently provides a reliable Latvian speech-to-text engine suitable for this app. Cloud services are available as optional, user-paid engines above.
- **Vosk** has no Latvian model.
- **Meta MMS** supports Latvian, but its licence (CC-BY-NC) forbids commercial use.
- **NVIDIA Canary-1B v2** supports Latvian, but it has no packaged runtime that works with this app yet.
- **Windows speech recognition** does not offer Latvian dictation.

## Requirements

- Windows 10 or 11, 64-bit.
- 8 GB RAM recommended (Whisper Large needs about 1.5 GB while transcribing).
- About 2 GB free disk space for all four engines.
- Optional: a GPU with a Vulkan driver.

## Build and run

You need the .NET 10 SDK (pinned in `global.json`), Rust stable MSVC and the Visual Studio C++ Build Tools. Build TinyASR with `./scripts/build-tinyasr.ps1`. Copy the DLL and notices from artifacts/tinyasr to the app output folder before running TinyASR.

```powershell
dotnet run --project src\RunaAI.Desktop
```

To create a self-contained build that runs without .NET installed:

```powershell
dotnet publish src\RunaAI.Desktop -c Release --self-contained -o publish
```

Then run `publish\RunaAI.exe`.

`nuget.config` limits package restore to nuget.org.

## Windows installer releases

The GitHub Actions workflow builds a self-contained, 64-bit Windows installer
and publishes a release after the Latvian smoke test and installer build succeed. The installer installs for the current user
without administrator rights, adds a Start menu shortcut and can be removed
from Windows Settings. Uninstalling leaves recordings, transcripts, settings
and downloaded models in `%LOCALAPPDATA%\RunaAI`.

To prepare a release after committing and pushing your changes:

```powershell
git tag v1.2.0
git push origin v1.2.0
```

Use a new tag in the form `vMAJOR.MINOR.PATCH` for each release. A main-branch version bump also triggers the release workflow, which creates the tag and publishes once the tests pass. Do not separately push a tag for a release already triggered by a version bump. The installer and SHA-256 checksum are attached to the published release.

**The installer and app are currently unsigned.** Windows SmartScreen or
other security software may warn users. The checksum detects accidental
changes but is not a code signature. A self-signed certificate does not
establish trust for the public. Free signing through
[SignPath Foundation](https://signpath.org/terms) requires an eligible
open-source project, an existing release, application and approval; this
project has not yet been approved. Signing is not configured in the workflow.

To build the installer locally, install Inno Setup 6 and run:

```powershell
./scripts/build-tinyasr.ps1
dotnet publish src\RunaAI.Desktop -c Release -r win-x64 --self-contained -p:Version=1.2.0 -o artifacts\publish
Copy-Item artifacts/tinyasr/* artifacts/publish/
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /DAppVersion=1.2.0 installer\RunaAI.iss
```

## Where data is stored

Everything lives in `%LOCALAPPDATA%\RunaAI`. To open it, use **Settings → Open data folder**.

| Path | Contents |
|---|---|
| `recordings\` | Audio files (M4A, or the original compressed format for imports) |
| `models\<engine>\` | Downloaded speech engines |
| `runaai.db` | Titles, transcripts and dates (SQLite) |
| `settings.json` | Preferences, measured speeds, provider endpoints and DPAPI-encrypted API keys |

The app does not upload data to a RunaAI server. When a cloud engine is selected and confirmed, the provider receives the audio and API key directly from the app. Local engines never upload audio.

To remove everything, delete that folder.
