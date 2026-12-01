# VoiceBalabolka (.NET 10 WPF)

VoiceStudio(`http://127.0.0.1:3900`)와 연동하는 Windows 전용 TTS 데스크톱 리더(C# / .NET 10 WPF)입니다.

## 주요 기능
- **문서 지원**: TXT(UTF-8/UTF-16/CP949/EUC-KR 자동 감지), EPUB, DOCX, PDF(`PdfPig`)
- **페이지네이션**: 300문장 단위 페이지 표시 및 페이지 끝 도달 시 자동 페이지 넘김
- **배속 및 볼륨**: VoiceStudio는 항상 `1.0x`로 합성하고 로컬에서 `FFmpeg`(`atempo`) 또는 내장 C# `WSOLA`로 `0.50x~5.00x` 피치 유지 배속, `winmm.dll` 네이티브 WAV 재생 및 `0~100%` 볼륨 조절
- **세션 유지**: 기존 Python 버전과 동일한 `%USERPROFILE%\.voicebalabolka\config.json` 경로에 마지막 문서, 읽던 위치, 목소리 ID, 배속, 볼륨, 발음 규칙 저장
- **일괄 저장**: 전체 문서를 `.wav` 오디오북 + `.srt`/`.lrc` 자막으로 저장

## 실행 및 빌드
- **바로 실행**: `run.bat` 실행 또는 `dotnet run`
- **EXE 빌드**: `build_exe.bat` 실행 (`publish\VoiceBalabolka.exe` 생성)
