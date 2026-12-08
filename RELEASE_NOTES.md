## VoiceBalabolka v1.0.0a

[English RELEASE_NOTES](RELEASE_NOTES.en.md)

VoiceStudio(`http://127.0.0.1:3900`)와 연동하는 `.NET 10 WPF` 기반 Windows 데스크톱 TTS 리더 첫 정식 릴리즈입니다.

### 주요 기능

* **다양한 문서 포맷 지원**: `TXT`(UTF-8 / UTF-16 / CP949 / EUC-KR 자동 감지), `EPUB`, `DOCX`, `PDF`([PdfPig](https://github.com/UglyToad/PdfPig)) 로드 및 문장 단위 분할

* **화면 맞춤 동적 페이지네이션**: 창 크기와 글꼴 크기에 맞춰 한 화면에 들어오는 분량만 페이지로 구성하고, 페이지 끝을 읽으면 다음 페이지 맨 위부터 이어서 재생

* **피치 유지 배속 및 선행 버퍼링**: VoiceStudio는 항상 `1.0x`로 합성하고 로컬에서 `FFmpeg`(`atempo`) 또는 내장 C# `WSOLA`로 `0.50x ~ 5.00x` 배속 처리, 백그라운드 선행 버퍼링으로 문장 간 끊김 최소화

* **VoiceStudio 미구동 시 자동 폴백**: VoiceStudio 연결이 없을 때도 Windows 내장 TTS([System.Speech](https://www.nuget.org/packages/System.Speech/10.0.0))와 **Edge 브라우저 신경망 TTS**로 즉시 읽기 지원

* **네이티브 WAV 재생 및 볼륨 조절**: `winmm.dll` 기반 재생 및 `0 ~ 100%` 볼륨 조절, 클립보드 자동 읽기 지원

* **SSOT 테마 시스템 & 테마 편집기**: 12종 내장 XAML 테마(투명도 테마 `50blue`, `60green`, `70orange` 포함), 실시간 하이라이트(`Adorner`)·색상 선택(`ColorDialog`) 테마 편집기, WCAG 기반 자동 대비 전경색 보정

* **커스텀 타이틀바 & 편의 기능**: 창 투명도 슬라이더(`20% ~ 100%`), `항상 위` 체크박스, 우측 설정 패널 접기/펼치기

* **SSOT 다국어 지원**: 12개 언어 JSON 기반 실시간 언어 전환 및 OS 언어 자동 감지

* **세션 자동 저장 & 오디오북 내보내기**: 마지막 문서·읽던 위치·목소리 ID·배속·볼륨·책갈피·발음 규칙 저장 및 전체 문서 `.wav` + `.srt`/`.lrc` 일괄 저장

### 배포 정보

* **배포 아카이브:** `VoiceBalabolkaV100a.zip`

* **SHA-256:** `ba1cf54a10a260a9b764ca07281fdadd56ca6f002a6137c2e74f55ed90ea62fd`

* **VirusTotal:** https://www.virustotal.com/gui/file/ba1cf54a10a260a9b764ca07281fdadd56ca6f002a6137c2e74f55ed90ea62fd

### 실행 안내

* 포터블 ZIP(`VoiceBalabolkaV100a.zip`) 압축 해제 후 `VoiceBalabolka.exe` 실행 (`.NET 10 Desktop Runtime` 필요)

* 단축키: `Ctrl+O`(열기), `Ctrl+F`(검색), `Ctrl+B`(책갈피), `Space`(재생/일시정지)

### 오픈소스 라이선스 고지 (Third-Party Licenses)

* [**PdfPig**](https://github.com/UglyToad/PdfPig) (v0.1.14) — Apache License 2.0

* [**System.Speech**](https://www.nuget.org/packages/System.Speech/10.0.0) (v10.0.0) — MIT License

* **.NET 10 / WPF** — MIT License

* **FFmpeg** (선택적 외부 CLI, 배포본 미포함) — 사용자 환경에 설치된 경우 별도 라이선스(LGPL/GPL) 적용