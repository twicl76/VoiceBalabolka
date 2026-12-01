## VoiceBalabolka v1.0.0

First official release of the Windows desktop TTS reader built with `.NET 10 WPF` that connects to VoiceStudio (`http://127.0.0.1:3900`).

### Key Features
- **Multiple Document Formats**: Loads `TXT` (auto-detects UTF-8 / UTF-16 / CP949 / EUC-KR), `EPUB`, `DOCX`, and `PDF` ([PdfPig](https://www.google.com/search?q=https%3A%2F%2Fgithub.com%2FUglyToad%2FPdfPig)) with sentence-level splitting
- **Viewport-Fitted Dynamic Pagination**: Fits only the sentences that fit on screen for the current window and font size, automatically continuing from the top of the next page upon reaching the bottom
- **Pitch-Preserving Speed & Prefetching**: Always synthesizes at `1.0x` on VoiceStudio, applies `0.50x – 5.00x` time-stretching locally via `FFmpeg` (`atempo`) or built-in C# `WSOLA`, and minimizes gaps between sentences with background prefetching
- **Automatic Fallback When VoiceStudio Is Offline**: Supports instant reading via **Windows built-in TTS ([System.Speech](https://www.google.com/search?q=https%3A%2F%2Fwww.nuget.org%2Fpackages%2FSystem.Speech%2F10.0.0))** and **Edge neural TTS** even without a VoiceStudio connection
- **Native WAV Playback & Volume Control**: `winmm.dll`-based playback with `0 – 100%` volume control and automatic clipboard reading
- **SSOT Theme System & Theme Editor**: 12 built-in XAML themes (including translucent `50blue`, `60green`, and `70orange`), live highlight (`Adorner`) and color picker (`ColorDialog`) theme editor, and WCAG-based automatic foreground contrast adjustment
- **Custom Title Bar & Convenience Features**: Window opacity slider (`20% – 100%`), `Always on Top` toggle, and collapsible right-hand settings panel
- **SSOT Multilingual UI**: Real-time switching across 12 JSON-based languages with automatic OS language detection
- **Session Persistence & Audiobook Export**: Saves the last opened document, reading position, voice ID, speed, volume, bookmarks, and pronunciation rules, and batch-exports the full document to `.wav` + `.srt`/`.lrc`

### Release Info
- **Release Archive:** `VoiceBalabolkaV100.zip`
- **SHA-256:** `e17e5f82df9a4b360559b17d933b61aa363a753f2dd9661eabbd39d177d10432`
- **VirusTotal:** https://www.virustotal.com/gui/file/e17e5f82df9a4b360559b17d933b61aa363a753f2dd9661eabbd39d177d10432

### Getting Started
- Extract the portable ZIP (`VoiceBalabolkaV100.zip`) and run `VoiceBalabolka.exe` (requires `.NET 10 Desktop Runtime`)
- Shortcuts: `Ctrl+O` (Open), `Ctrl+F` (Search), `Ctrl+B` (Bookmark), `Space` (Play/Pause)

### Third-Party Licenses
- **[PdfPig](https://www.google.com/search?q=https%3A%2F%2Fgithub.com%2FUglyToad%2FPdfPig)** (v0.1.14) — Apache License 2.0
- **[System.Speech](https://www.google.com/search?q=https%3A%2F%2Fwww.nuget.org%2Fpackages%2FSystem.Speech%2F10.0.0)** (v10.0.0) — MIT License
- **.NET 10 / WPF** — MIT License
- **FFmpeg** (optional external CLI, not bundled) — Subject to FFmpeg's own license (LGPL v2.1+ / GPL) when installed separately by the user
