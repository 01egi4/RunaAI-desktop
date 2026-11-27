# RunaAI Desktop

Free, fully offline Latvian speech-to-text for Windows. It is the desktop companion of the RunaAI Android app.

Record from the microphone, or import audio or video files. Transcription runs on your own computer, so no audio ever leaves it. There are no accounts, subscriptions or cloud services.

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
- **Edit, copy, print/PDF, and export** to Word (.docx) or text (.txt).
- **Read aloud** using a Latvian Windows voice, if one is installed.
- **Manage recordings:**
  - Search, rename and multi-select.
  - Delete only the audio (keeping the transcript) or the whole recording.
  - Share the audio file.
- **CPU by default.** Whisper engines can optionally use a Vulkan GPU (Settings → Processor).

## Speech engines

All engines are free, open models that run offline. Pick one in **Settings → Speech engines**, or use the drop-down next to the **Transcribe** button. Each engine is downloaded once, and every file is verified against its SHA-256 hash.

| Engine | Size | Speed* | Accuracy | Licence | Credit |
|---|---|---|---|---|---|
| **Whisper Large v3 · Latvian** (default) | 848 MB | ~1.2 s per audio second | Best | Apache-2.0 | [AI Lab IMCS, University of Latvia](https://huggingface.co/AiLab-IMCS-UL/whisper-large-v3-lv-late-cv19) |
| **Whisper Small · Latvian** | 465 MB | ~0.65 s per audio second | Good; can skip or repeat words | Apache-2.0 | [Raivis Dejus](https://huggingface.co/RaivisDejus/whisper-small-lv) |
| **NVIDIA Parakeet TDT 0.6B v3** | 640 MB | ~0.2 s per audio second | Draft quality for Latvian | CC-BY-4.0 | [NVIDIA](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3), via [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) |

\* Measured on CPU with an Intel Core Ultra 7 165H. The app learns your computer's speed and uses it for progress estimates.

How each engine runs:

- **Whisper engines** run through [whisper.cpp](https://github.com/ggml-org/whisper.cpp) using [Whisper.net](https://github.com/sandrohanea/whisper.net).
- **Parakeet** runs through [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx).
  - [Silero VAD](https://github.com/snakers4/silero-vad) (MIT) splits the audio into phrases.
  - This gives real progress, and Cancel takes effect between phrases.

### Why not other options?

- **LLMs / audio LLMs** such as Voxtral, Phi-4-multimodal and Qwen-Audio do not support Latvian speech. Cloud LLMs would break the "free and offline" promise.
- **Vosk** has no Latvian model.
- **Meta MMS** supports Latvian, but its licence (CC-BY-NC) forbids commercial use.
- **NVIDIA Canary-1B v2** supports Latvian, but it has no packaged runtime that works with this app yet.
- **Windows speech recognition** does not offer Latvian dictation.

## Requirements

- Windows 10 or 11, 64-bit.
- 8 GB RAM recommended (Whisper Large needs about 1.5 GB while transcribing).
- About 2 GB free disk space for all three engines.
- Optional: a GPU with a Vulkan driver.

## Build and run

You need the .NET 10 SDK; the version is pinned in `global.json`.

```powershell
dotnet run --project src\RunaAI.Desktop
```

To create a self-contained build that runs without .NET installed:

```powershell
dotnet publish src\RunaAI.Desktop -c Release --self-contained -o publish
```

Then run `publish\RunaAI.exe`.

`nuget.config` limits package restore to nuget.org.

## Where data is stored

Everything lives in `%LOCALAPPDATA%\RunaAI`. To open it, use **Settings → Open data folder**.

| Path | Contents |
|---|---|
| `recordings\` | Audio files (M4A, or the original compressed format for imports) |
| `models\<engine>\` | Downloaded speech engines |
| `runaai.db` | Titles, transcripts and dates (SQLite) |
| `settings.json` | Preferences and measured transcription speeds |

To remove everything, delete that folder.
