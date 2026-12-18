# Hermes DevDesk

**[⬇ Hermes DevDesk 최신 설치본 v0.8.100 다운로드 (Windows x64)](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.100/HermesDevDesk-0.8.100-win-x64-Setup.exe)**

**기존 버전 자동 업데이트:** 0.8.93 이하에서는 [0.8.94 전환판](https://github.com/jhham0322/HermesDevDesk/releases/tag/v0.8.94)을 먼저 거칩니다. 위 설치 파일은 0.8.100을 직접 설치할 때 사용하세요.

**0.8.100 지속 모드:** 입력창에서 켜면 진척이 있는 작업을 완료 검증까지 이어갑니다. 사용자 정지와 승인 대기는 유지합니다.

**0.8.98 로컬 모델 토큰 한도 복구:** 답변 분량 때문에 생성 전에 거부된 로컬 작업 요청은 입력을 유지하고 답변 한도만 줄여 한 번 다시 시도합니다. Basalt 설정은 바뀌지 않습니다.

**0.8.97 작업 재개:** 대화 한도에 가까워지면 기존 기록을 보존하고 남은 작업에 필요한 문맥만 줄입니다. 앱을 다시 열면 같은 방에서 ‘재개하기’를 사용할 수 있습니다.

**API 체커:** 도움말 → API 체커에서 요청 흐름과 Swagger 검사를 열 수 있습니다. 저장된 기록과 OpenAPI JSON을 비교하며 외부 API를 자동 호출하지 않습니다.

**0.8.92:** 왼쪽 업데이트 버튼으로 서명이 확인된 새 버전을 내려받고 설치한 뒤 다시 시작합니다. 실행 중인 작업이 있으면 끝날 때까지 기다립니다.

**0.8.91:** 일반 채팅에서 작업 도구는 기본으로 꺼져 있습니다. 사용하려면 해당 채팅에서 작업 모드를 켜세요. 설정의 OpenAI 이미지 API는 별도 API 키와 요청 전 확인이 필요합니다.

**0.8.90:** 채팅별 모델·추론 수준 저장, 숨길 수 있는 작업 세부정보, 앱 안 이미지 미리보기와 확대를 추가했습니다.

**0.8.88 등록 모델 전송 수정:** 하이픈이 있는 등록 모델 연결 ID를 정상 인식합니다. 기존 모델과 인증 정보는 보존합니다.

**0.8.87 내 Dot 열기:** 데브데스크의 버튼이 기본 브라우저에서 공식 ChatGPT Dot을 엽니다. 채팅과 통화는 ChatGPT에서 진행됩니다.

**0.8.86 자동 업데이트:** 이번 버전은 수동 설치하세요. 이후 업데이트는 서명을 확인해 내려받으며, 업데이트 확인 메뉴에서 자동 설치를 켜면 작업 중이 아닐 때 정상 종료 후 설치합니다. [자동 업데이트 안내](../docs/automatic-updates.md)

**0.8.85 Qwen/Ollama 자동 시작:** 등록 모델 설정에서 자동 시작을 켜고 채팅에 지정하면 첫 메시지를 보낼 때만 준비를 확인해 시작합니다. 앱 실행이나 채팅을 여는 것만으로는 켜지지 않습니다. [설정 안내](../docs/local-model-autostart.md)

**0.8.84 ChatGPT 연결 수정:** 선택한 ChatGPT 모델이 시작하기도 전에 실패하던 문제를 고쳤습니다. 등록한 로컬 모델과 기존 설정은 유지됩니다.

**0.8.83 대화와 전송:** 간단한 인사·모델 질문은 계획 없이 한 번만 보내고, 내부 단계와 라운드 안내는 기본 대화 화면에서 숨깁니다. 실패한 채팅에서도 등록 모델을 선택하면 전송 상태를 새로 반영합니다.

**0.8.82 모델 선택:** ChatGPT 계정이 제공하는 모델과 지원 추론 수준을 선택할 수 있습니다. 별도로 저장한 로컬·API 모델은 작업창의 ‘등록 모델’에서 선택하세요.

**0.8.81 로컬 AI 연결:** 연결 설정에서 Ollama 또는 LM Studio 주소를 고르거나 사설 서버 주소를 입력하고, 모델 목록을 불러와 저장하세요. 이미 실행 중인 OpenAI 호환 서버를 사용합니다.

Hermes DevDesk는 Windows에서 프로젝트와 AI 작업 대화를 관리하는 도구입니다. 푸셔(Pusher)는 선택한 파일만 지정한 Git 브랜치로 보내는 별도 도구입니다.

## Windows 설치 파일

| 프로그램 | 최신 버전 | 다운로드 |
| --- | --- | --- |
| Hermes DevDesk | **0.8.100** | [Windows x64 설치 파일](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.100/HermesDevDesk-0.8.100-win-x64-Setup.exe) · [릴리스 정보](https://github.com/jhham0322/HermesDevDesk/releases/tag/v0.8.100) |
| Hermes DevDesk 자동 업데이트 전환판 | 0.8.94 | [0.8.93 이하용 전환판](https://github.com/jhham0322/HermesDevDesk/releases/tag/v0.8.94) |
| 푸셔 (Pusher) | **1.2.12** | [SelectiveGitPush-1.2.12-win-x64-Setup.exe](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/SelectiveGitPush-1.2.12-win-x64-Setup.exe) · [이전 1.2.10](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/SelectiveGitPush-1.2.10-win-x64-Setup.exe) · [이전 1.2.8](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/SelectiveGitPush-1.2.8-win-x64-Setup.exe) |
| SSO 요청 비교기 | **1.0.0** | [Windows 설치 파일](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/downloads/SsoRequestCheck-1.0.0-Windows-Setup.exe) |
| API 테스트 데스크 | **1.0.5** | [ApiTestDesk-1.0.5-win-x64-Setup.exe](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/downloads/ApiTestDesk-1.0.5-win-x64-Setup.exe) |

- **Hermes DevDesk 0.8.80:** 파일 목록에서 원격 브랜치의 파일 하나를 제거하거나 이전 버전으로 복원할 수 있습니다. 로컬 파일과 기존 이력은 그대로입니다.
- **Hermes DevDesk 0.8.79:** 가운데 채팅의 입력창을 접으면 입력창과 전송만 남고, 작업 중에는 실행 상태가 표시됩니다. 펼치면 기존 옵션이 돌아옵니다.
- **Hermes DevDesk 0.8.78:** 답변이 들어올 때 불필요한 화면 갱신을 줄였고, 긴 채팅 기록 저장을 개선했습니다.
- **푸셔 1.2.12:** 파일 목록에 경로 텍스트를 드래그하거나 Ctrl+V로 붙여넣을 수 있습니다. 한 줄에 한 경로를 넣고, 추가하지 못한 파일은 이름과 이유를 확인하세요. ‘다른 이름으로 저장’은 설정과 파일 목록을 별도 프로젝트에 복사하며 원본과 인증 키·푸시 로그는 건드리지 않습니다.
- **푸셔 1.2.10:** 원격 브랜치에 잘못 올린 파일은 ‘서버에서 이 파일 삭제…’로 지울 수 있습니다. 저장소, 브랜치, 파일 경로를 확인한 뒤 선택한 파일만 삭제하는 새 커밋을 올립니다. PC 파일과 과거 이력은 그대로입니다.
- **푸셔 원격 복원:** 첨부 목록의 파일을 우클릭해 ‘원격 버전으로 교체(Restore)’를 선택하세요. 내 파일과 서버 파일을 나란히 보며 필요한 변경을 반영할 수 있고, 수정 전 파일이 있다면 세 버전을 비교할 수 있습니다. 저장하면 기존 내 파일을 백업한 뒤 로컬 파일 하나만 바꿉니다. 자동 커밋·푸시는 없습니다.
- **SSO 요청 비교기 1.0.0:** 정상 API와 문제 요청의 쿠키·Authorization 유무를 비교하는 별도 도구입니다. 토큰 값을 표시하거나 저장하지 않으며, 앱 안에 Tomcat 확인 가이드가 있습니다. 서명되지 않은 설치본이므로 회사 PC에서는 사내 설치 정책을 먼저 확인하세요.
- **API 테스트 데스크 1.0.5:** 회사 AI 인증 키를 현재 Windows 계정에 암호화해 저장합니다. Base URL 연결 상태 표시, OpenAPI·Swagger 문서 열기, JSON·TXT·Markdown·DOCX의 스펙 불러오기와 회사 AI 스펙 초안을 지원합니다. 실제 요청은 주소와 내용을 확인하고 검사 버튼을 눌렀을 때 한 번만 전송됩니다. Windows x64의 서명되지 않은 별도 설치본입니다.
