# VoiceBalabolka (V100a)

[English README](https://github.com/twicl76/VoiceBalabolka/blob/main/RELEASE_NOTES.en.md)

VoiceStudio(`http://127.0.0.1:3900`)와 연동하는 Windows 전용 TTS 데스크톱 리더(C# / .NET 10 WPF)입니다.

## 주요 기능
- **문서 지원**: `TXT`(UTF-8 / UTF-16 / CP949 / EUC-KR 자동 감지), `EPUB`, `DOCX`, `PDF`(`PdfPig`)
- **화면 맞춤 동적 페이지네이션**: `FormattedText`로 창 크기·글꼴 크기에 맞춰 한 화면에 들어가는 문장만 페이지로 구성하며, 페이지 끝까지 읽으면 다음 페이지 맨 위부터 이어서 재생합니다.
- **배속 및 선행 버퍼링**: VoiceStudio는 항상 `1.0x`로 합성하고, 로컬에서 `FFmpeg`(`atempo`) 또는 내장 C# `WSOLA`로 `0.50x ~ 5.00x` 피치 유지 배속을 처리합니다. 백그라운드 선행 버퍼링으로 문장 간 끊김을 줄입니다.
- **네이티브 WAV 재생 및 볼륨**: `winmm.dll` 기반 `NativeWavPlayer`와 `0 ~ 100%` PCM 볼륨 조절을 지원합니다.
- **SSOT 테마 시스템 & 테마 편집기**: `theme/*.xaml`(12종 내장, 투명도 테마 `50blue`·`60green`·`70orange` 포함) 및 `Config\Themes\*.xaml` 외부 커스텀 테마를 실시간 전환하며, WCAG 휘도 대비 계산으로 본문·선택 줄·UI 전경색을 자동 보정합니다.
- **SSOT 다국어 지원**: `Languages/*.json`(12개 언어) 기반 실시간 언어 전환 및 최초 실행 시 OS 언어 자동 감지를 지원합니다.
- **접이식 우측 패널**: 상단 `▶ 설정 접기` / `◀ 설정 열기` 버튼으로 재생 중 설정 영역을 접어 본문 영역을 넓게 볼 수 있습니다.
- **세션 자동 저장**: `%USERPROFILE%\.voicebalabolka\config.json`에 마지막 문서, 읽던 위치, 목소리 ID, 배속, 볼륨, 테마, 언어, 발음 규칙, 책갈피, 패널 접힘 상태를 저장합니다.
- **일괄 저장**: 전체 문서를 `.wav` 오디오북과 `.srt` / `.lrc` 자막 파일로 내보냅니다..

## 단축키
- `Ctrl + O`: 문서 열기
- `Ctrl + F`: 본문 검색
- `Ctrl + B`: 현재 위치 책갈피 추가
- `Space`: 재생 / 일시정지

## 실행 및 빌드
- **요구 사항**: `.NET 10 SDK` (Windows), 선택 사항으로 `ffmpeg`(PATH 등록 시 고속 배속 사용, 미설치 시 내장 WSOLA 자동 사용)
- **바로 실행**: `run.bat` 실행 또는 `dotnet run`
- **단일 EXE 빌드**: `build_exe.bat` 실행 (`publish\VoiceBalabolka.exe` 생성)

## 배포 정보
- **배포 아카이브:** `VoiceBalabolkaV100a.zip`
- **SHA-256 (`VoiceBalabolkaV100a.zip`):** `b3e35e7433dee1b9c18262e2dbf684296f7c81f08df04d48bd6db009f2eba29e`
- **VirusTotal 검사 결과:** https://www.virustotal.com/gui/file/b3e35e7433dee1b9c18262e2dbf684296f7c81f08df04d48bd6db009f2eba29e
