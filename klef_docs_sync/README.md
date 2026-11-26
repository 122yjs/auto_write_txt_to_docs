# KLEF Docs Sync

KLEF가 저장한 공문 요약을 TXT로 보관하고 전용 Google 문서에 추가하는 Windows 도구입니다. 원본 요약 파일의 변경을 약 15초 간격으로 확인합니다. Google 문서에 기록한 문서 번호는 다시 추가하지 않습니다.

## 빌드와 실행

저장소 루트에서 PowerShell로 빌드합니다. Windows의 .NET Framework에 포함된 컴파일러를 사용합니다.

```powershell
.\klef_docs_sync\build.ps1
.\build\klef-docs-sync\KLEFDocsSyncUI.exe
```

UI에서 Windows 예약 작업 `KLEFDocsSync`의 실행 여부를 확인하고 시작·중지할 수 있습니다. 최근 Google Docs 반영 시각과 건수, KLEF 요약 파일 갱신 시각, Google Docs와 로그 바로가기를 제공합니다.

상태 창을 닫으면 Windows 알림 영역에 남습니다. 트레이 아이콘에서 **상태 창 열기**, **옵션…**, **트레이 종료**를 선택할 수 있습니다. 옵션 창은 설정을 추가할 때 사용할 화면입니다. 트레이를 종료해도 예약 작업은 계속 실행됩니다.

## 동기화 작업

Google API 라이브러리가 설치된 Python 3.8 이상 환경과 `auto_write_txt_to_docs`에서 발급받은 Google OAuth 토큰이 필요합니다. 같은 환경에서 수동으로 초기화한 뒤, Windows 작업 스케줄러에서 현재 사용자 로그인 시 `pythonw.exe`로 스크립트의 `--watch` 모드를 실행하도록 구성합니다.

| 모드 | 동작 |
| --- | --- |
| `python klef_docs_sync.py --create` | 대상 설정이 없으면 소유자만 접근하는 전용 Google 문서를 만들고 한 번 동기화 |
| `python klef_docs_sync.py` | 이미 설정한 문서로 한 번 동기화 |
| `pythonw klef_docs_sync.py --watch` | 완료 요약을 백그라운드로 계속 동기화 |

스크립트는 `%LOCALAPPDATA%\KLEF-Helper\summaries.json`을 읽습니다. 대상 문서 설정(`destination.json`), TXT(`txt\`), 동기화 로그(`sync.log`)는 `%LOCALAPPDATA%\KLEF-Docs-Sync`에 저장합니다.
