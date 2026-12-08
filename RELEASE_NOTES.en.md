## VoiceBalabolka v1.0.0a

[Korean RELEASE_NOTES](RELEASE_NOTES.md)

First official release of **VoiceBalabolka**, a Windows desktop TTS reader built with `.NET 10 WPF` for VoiceStudio (`http://127.0.0.1:3900`).

### Key Features
- **Document Format Support**: Loads `TXT` (auto-detects UTF-8 / UTF-16 / CP949 / EUC-KR), `EPUB`, `DOCX`, and `PDF` ([PdfPig](https://github.com/UglyToad/PdfPig)) with TTS-safe sentence segmentation.
- **Viewport-Fitted Dynamic Pagination**: Dynamically calculates pages to fit the current window and font size, flipping cleanly from the bottom of one page to the top of the next.
- **Pitch-Preserving Speed & Prefetching**: Synthesizes at `1.0x` on VoiceStudio, then applies `0.50x – 5.00x` local time-stretching via `FFmpeg` (`atempo`) or built-in C# `WSOLA` with pre-stretch silence padding and background sentence prefetching.
- **Automatic Offline/Browser TTS Fallback**: Falls back to **Windows built-in TTS ([System.Speech](https://www.nuget.org/packages/System.Speech/10.0.0))** and **Edge Browser Neural TTS** when VoiceStudio is not running.
- **Native In-Memory Audio & Volume**: Direct `winmm.dll` `waveOut` playback with `0 – 100%` PCM volume scaling and clipboard auto-read.
- **SSOT Theme System & Theme Editor**: 12 built-in XAML themes (including translucent `50blue`, `60green`, `70orange`), live `Adorner` target highlighting, `ColorDialog` picker, and automatic WCAG contrast foregrounds.
- **Custom Titlebar & Ergonomics**: Window opacity slider (`20% – 100%`), `Always on Top` checkbox, and collapsible right-hand settings panel.
- **SSOT Multilingual UI**: 12 languages via `Languages/*.json` with OS language auto-detection and instant runtime switching.
- **Session Persistence & Batch Export**: Saves reading position, voice ID, speed, volume, bookmarks, and pronunciation rules in `%USERPROFILE%\.voicebalabolka\config.json`, and exports `.wav` audiobooks with `.srt` / `.lrc` subtitles.

### Release Info
- **Release Archive:** `VoiceBalabolkaV100a.zip`
- **SHA-256:** `ba1cf54a10a260a9b764ca07281fdadd56ca6f002a6137c2e74f55ed90ea62fd`
- **VirusTotal:** https://www.virustotal.com/gui/file/ba1cf54a10a260a9b764ca07281fdadd56ca6f002a6137c2e74f55ed90ea62fd

### Quick Start
- Extract `VoiceBalabolkaV100a.zip` and run `VoiceBalabolka.exe` (requires `.NET 10 Desktop Runtime`).
- Shortcuts: `Ctrl+O` (Open), `Ctrl+F` (Search), `Ctrl+B` (Bookmark), `Space` (Play / Pause).

### Third-Party Open Source Licenses
- **[PdfPig](https://github.com/UglyToad/PdfPig)** (v0.1.14) — Apache License 2.0
- **[System.Speech](https://www.nuget.org/packages/System.Speech/10.0.0)** (v10.0.0) — MIT License
- **.NET 10 / WPF** — MIT License
- **FFmpeg** (Optional external CLI, not bundled) — Subject to user-installed LGPL/GPL license terms
