# VoiceBalabolka (V100a)

[한국어 README](README.md)

A Windows desktop TTS reader built with C# and `.NET 10 WPF` that connects to VoiceStudio (`http://127.0.0.1:3900`).

## Key Features
- **Document Formats**: `TXT` (auto-detects UTF-8 / UTF-16 / CP949 / EUC-KR), `EPUB`, `DOCX`, and `PDF` (`PdfPig`).
- **Viewport-Fitted Dynamic Pagination**: Uses WPF `FormattedText` to fit each page cleanly to the current window and font size, flipping cleanly to the top of the next page when reaching the bottom.
- **Pitch-Preserving Speed & Prefetching**: Always synthesizes at `1.0x` on VoiceStudio, then applies `0.50x – 5.00x` time-stretching locally via `FFmpeg` (`atempo`) with a built-in C# `WSOLA` fallback, paired with background sentence prefetching.
- **Native WAV Playback & Volume**: Uses `winmm.dll` (`NativeWavPlayer`) with `0 – 100%` PCM volume scaling.
- **SSOT Theme System & Theme Editor**: Supports 12 built-in XAML themes (`theme/*.xaml`, including translucent `50blue`, `60green`, and `70orange`) and external custom themes in `Config\Themes\*.xaml`, with automatic WCAG contrast foreground calculation for the reader, selected row, and UI controls.
- **SSOT Multilingual UI**: Supports 12 languages (`Languages/*.json`) with OS UI language auto-detection on first launch and instant runtime switching without restart.
- **Collapsible Settings Panel**: Toggle the right-hand settings panel (`Hide Settings` / `Show Settings`) to maximize reading space during playback.
- **Session Persistence**: Saves the last opened file, reading position, voice ID, speed, volume, theme, language, pronunciation rules, bookmarks, and panel state to `%USERPROFILE%\.voicebalabolka\config.json`.
- **Batch Audiobook Export**: Exports the full document to a merged `.wav` file with optional `.srt` and `.lrc` subtitles.

## Keyboard Shortcuts
- `Ctrl + O`: Open document
- `Ctrl + F`: Search text
- `Ctrl + B`: Add bookmark at current sentence
- `Space`: Play / Pause

## Run & Build
- **Requirements**: `.NET 10 SDK` (Windows). `ffmpeg` on `PATH` is optional (falls back to built-in WSOLA if unavailable).
- **Run**: Execute `run.bat` or `dotnet run`
- **Publish Single EXE**: Execute `build_exe.bat` (outputs `publish\VoiceBalabolka.exe`)

## Release Info
- **Release Archive:** `VoiceBalabolkaV100a.zip`
- **SHA-256 (`VoiceBalabolkaV100a.zip`):** `0a06c9646b8bc2f1ed50e450fb4b1215847bf72c9c34150706ce5a3afd608865`
- **VirusTotal Report:** https://www.virustotal.com/gui/file/0a06c9646b8bc2f1ed50e450fb4b1215847bf72c9c34150706ce5a3afd608865
