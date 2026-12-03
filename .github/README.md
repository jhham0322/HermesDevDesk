# Hermes DevDesk

Hermes DevDesk는 Windows에서 프로젝트와 AI 작업 대화를 관리하는 도구입니다. 푸셔(Pusher)는 선택한 파일만 지정한 Git 브랜치로 보내는 별도 도구입니다.

## Windows 설치 파일

| 프로그램 | 최신 버전 | 다운로드 |
| --- | --- | --- |
| Hermes DevDesk | **0.8.78** | [Windows x64 설치 파일](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.78/HermesDevDesk-0.8.78-win-x64-Setup.exe) · [릴리스 정보](https://github.com/jhham0322/HermesDevDesk/releases/tag/v0.8.78) |
| 푸셔 (Pusher) | **1.2.8** | [SelectiveGitPush-1.2.8-win-x64-Setup.exe](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/SelectiveGitPush-1.2.8-win-x64-Setup.exe) |
| SSO 요청 비교기 | **1.0.0** | [Windows 설치 파일](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/downloads/SsoRequestCheck-1.0.0-Windows-Setup.exe) |
| API 테스트 데스크 | **1.0.2** | [Windows 설치 파일](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/downloads/ApiTestDesk-1.0.2-Windows-Setup.exe) |

- **Hermes DevDesk 0.8.78:** 답변이 들어올 때 불필요한 화면 갱신을 줄였고, 긴 채팅 기록 저장을 개선했습니다.
- **푸셔 1.2.8:** 첨부 목록의 파일을 우클릭해 ‘원격 버전으로 교체(Restore)’를 선택하세요. 내 파일과 서버 파일을 나란히 보며 필요한 변경을 반영할 수 있고, 수정 전 파일이 있다면 세 버전을 비교할 수 있습니다. 저장하면 기존 내 파일을 백업한 뒤 로컬 파일 하나만 바꿉니다. 자동 커밋·푸시는 없습니다.
- **SSO 요청 비교기 1.0.0:** 정상 API와 문제 요청의 쿠키·Authorization 유무를 비교하는 별도 도구입니다. 토큰 값을 표시하거나 저장하지 않으며, 앱 안에 Tomcat 확인 가이드가 있습니다. 서명되지 않은 설치본이므로 회사 PC에서는 사내 설치 정책을 먼저 확인하세요.
- **API 테스트 데스크 1.0.2:** Swagger/OpenAPI JSON, 즐겨찾기, 스펙 변경 비교, 문서 없는 API의 관찰 기반 초안을 지원합니다. API 검사는 실제 요청과 응답, 색상 판정과 이유를 표시합니다. 입력·응답 예시를 복사하거나 회사 AI에 판정 요약 분석을 요청할 수 있습니다. SSO는 기본 브라우저에서 확인합니다. 서명되지 않은 별도 설치본입니다.
