# Hermes DevDesk 0.8.86

## [⬇ 최신 Windows 설치본 다운로드 · v0.8.100 (64비트)](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.100/HermesDevDesk-0.8.100-win-x64-Setup.exe)

**0.8.92:** 왼쪽 업데이트 버튼으로 서명이 확인된 새 버전을 내려받고 설치한 뒤 다시 시작합니다. 실행 중인 작업이 있으면 끝날 때까지 기다립니다.

**0.8.91:** 일반 채팅에서 작업 도구는 기본으로 꺼져 있습니다. 사용하려면 해당 채팅에서 작업 모드를 켜세요. 설정의 OpenAI 이미지 API는 별도 API 키와 요청 전 확인이 필요합니다.

**0.8.90:** 채팅별 모델·추론 수준 저장, 숨길 수 있는 작업 세부정보, 앱 안 이미지 미리보기와 확대를 추가했습니다.

**0.8.88 등록 모델 전송 수정:** 하이픈이 있는 등록 모델 연결 ID를 정상 인식합니다. 기존 모델과 인증 정보는 보존합니다.

**0.8.87 내 Dot 열기:** 데브데스크의 버튼이 기본 브라우저에서 공식 ChatGPT Dot을 엽니다. 채팅과 통화는 ChatGPT에서 진행됩니다.

**0.8.86 자동 업데이트:** 이번 버전은 수동 설치하세요. 이후 업데이트는 서명을 확인해 내려받으며, 업데이트 확인 메뉴에서 자동 설치를 켜면 작업 중이 아닐 때 정상 종료 후 설치합니다. [자동 업데이트 안내](docs/automatic-updates.md)

**0.8.85 Qwen/Ollama 자동 시작:** 등록 모델 설정에서 자동 시작을 켜고 채팅에 지정하면 첫 메시지를 보낼 때만 준비를 확인해 시작합니다. 앱 실행이나 채팅을 여는 것만으로는 켜지지 않습니다. [설정 안내](docs/local-model-autostart.md)

**0.8.84 ChatGPT 연결 수정:** 선택한 ChatGPT 모델이 시작하기도 전에 실패하던 문제를 고쳤습니다. 등록한 로컬 모델과 기존 설정은 유지됩니다.

**0.8.83 대화와 전송:** 간단한 인사·모델 질문은 계획 없이 한 번만 보내고, 내부 단계와 라운드 안내는 기본 대화 화면에서 숨깁니다. 실패한 채팅에서도 등록 모델을 선택하면 전송 상태를 새로 반영합니다.

**0.8.82 모델 선택:** ChatGPT 계정이 제공하는 모델과 지원 추론 수준을 선택할 수 있습니다. 별도로 저장한 로컬·API 모델은 작업창의 ‘등록 모델’에서 선택하세요.

**0.8.81 로컬 AI 연결:** 연결 설정에서 Ollama 또는 LM Studio 주소를 고르거나 사설 서버 주소를 입력하고, 모델 목록을 불러와 저장하세요. 이미 실행 중인 OpenAI 호환 서버를 사용합니다.

원격 브랜치 파일 제거·이전 버전 복원 추가 · [최신 릴리스와 변경 사항](https://github.com/jhham0322/HermesDevDesk/releases/latest)

**푸셔(Pusher) 1.2.10 · Windows 64비트** — 선택한 파일만 푸시하거나 원격 브랜치에서 삭제할 수 있습니다. 원격 삭제는 PC 파일과 과거 커밋을 변경하지 않습니다. [설치 파일 다운로드](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/SelectiveGitPush-1.2.10-win-x64-Setup.exe)

[이전 푸셔 1.2.8 다운로드](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/SelectiveGitPush-1.2.8-win-x64-Setup.exe) · [이전 푸셔 1.2.4 다운로드](https://github.com/jhham0322/HermesDevDesk/raw/refs/heads/main/SelectiveGitPush-Setup-win-x64.exe)

앱 상단 **ChatGPT 로그인**은 OpenAI의 [Sign in with ChatGPT](https://developers.openai.com/siwc/token-sharing-open-source/sign-in)를 사용합니다. 브라우저에서 Hermes DevDesk 로그인과 플랜 사용을 승인하면 해당 계정의 모델이 표시됩니다. **ChatGPT 계정**에서 로그인 프로필을 선택하거나 사용량을 관리하고 로그아웃할 수 있습니다.

**[AI 챗봇 v1.0.23 Java 소스 5개 다운로드](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.23-source.zip)** · 기존 Spring 앱의 `com.skhynix.hcp.srp.agent` 패키지용. 포털 컨텍스트의 메시지 전송 URI는 `POST /securityportal-apis/aiChat/chat2/send`입니다.

채팅 시작은 `POST /securityportal-apis/aiChat/chat/start`에 JSON `{}`를 전송합니다. 포털의 인증된 사용자명 또는 기존 Bearer 토큰을 사용합니다. 포털이 서버 세션에 로그인 ID(문자열 또는 `Principal`)를 저장하는 경우 `CHAT_AUTH_SESSION_ATTRIBUTE`에 해당 속성 이름을 지정하세요.

기존 로그인 서비스가 사번을 제공하면 회사 앱의 기존 `@Configuration`에 `AiChatController.PortalEmployeeResolver` 타입의 `@Bean`을 등록할 수 있습니다. 등록한 함수는 매 요청에서 인증된 사번을 반환하고 로그인하지 않은 경우 `null`을 반환해야 합니다. 이 함수가 등록되면 포털 사용자 식별에 우선 사용되며, 기존에 별도 등록한 Bearer 토큰도 지원합니다.

[이전 버전 AI 챗봇 v1.0.22 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.22-source.zip)

[이전 버전 AI 챗봇 v1.0.21 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.21-source.zip)

[이전 버전 AI 챗봇 v1.0.19 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.19-source.zip)

[이전 버전 AI 챗봇 v1.0.18 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.18-source.zip)

[이전 버전 AI 챗봇 v1.0.17 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.17-source.zip)

[이전 버전 AI 챗봇 v1.0.16 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.16-source.zip)

[이전 버전 AI 챗봇 v1.0.15 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.15-source.zip)

[이전 버전 AI 챗봇 v1.0.14 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.14-source.zip)

[이전 버전 AI 챗봇 v1.0.13 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.13-source.zip)

[이전 버전 AI 챗봇 v1.0.12 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.12-source.zip)

[이전 버전 AI 챗봇 v1.0.11 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.11-source.zip)

[이전 버전 AI 챗봇 v1.0.10 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.10-source.zip)

[이전 버전 AI 챗봇 v1.0.9 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.9-source.zip)

[이전 버전 AI 챗봇 v1.0.8 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.8-source.zip)

[이전 버전 AI 챗봇 v1.0.7 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.7-source.zip)

[이전 버전 AI 챗봇 v1.0.6 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.6-source.zip)

[이전 버전 AI 챗봇 v1.0.5 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.5-source.zip)

[이전 버전 AI 챗봇 v1.0.4 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.4-source.zip)

[이전 버전 AI 챗봇 v1.0.3 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.3-source.zip)

[이전 버전 AI 챗봇 v1.0.2 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.2-source.zip)

[이전 버전 AI 챗봇 v1.0.1 소스 ZIP](https://raw.githubusercontent.com/jhham0322/HermesDevDesk/main/downloads/ai-chatbot-1.0.1-source.zip)

**[이전 버전 AI 챗봇 v1.0.0 소스 ZIP](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.47/ai-chatbot-1.0.0-source.zip)**

[이전 버전 v0.8.72 설치 파일](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.72/HermesDevDesk-0.8.72-win-x64-Setup.exe) · [포터블 ZIP (v0.8.72)](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.72/HermesDevDesk-0.8.72-win-x64-Portable.zip) · [최신 릴리스](https://github.com/jhham0322/HermesDevDesk/releases/latest)

작업 결과 전체를 저장합니다. 응답 스트림이 불완전하게 종료되면 해당 결과를 완료로 기록하지 않습니다.


# Hermes DevDesk 0.8.44 — length responses and daily-token recovery

[이전 버전 v0.8.44 설치 파일](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.44/HermesDevDesk-0.8.44-win-x64-Setup.exe) · [포터블 ZIP](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.44/HermesDevDesk-0.8.44-win-x64-Portable.zip) · [최신 릴리스](https://github.com/jhham0322/HermesDevDesk/releases/latest)

- Chat Completions `finish_reason=length` with no answer is now a valid incomplete response, not a generic server-format failure. It is not a daily-token quota or success. Truncated tool calls are not executable output; private reasoning stays private.
- Explicit daily-token exhaustion schedules the existing checkpoint for the next daily reset at 09:10 Korea time. The app must be open with an eligible saved model connection; an overdue reservation is checked after reconnect. No machine wake or guaranteed provider reset is claimed.
- Stop cancels the reservation. Persisted exclusive claims prevent duplicate requests, uncertain admissions require review, and automatic quota retries stop after three attempts. Authentication, permission, payment, generic HTTP 429, content filtering, one-response length and uncertain side effects are not automatically retried.
- This release preserves existing settings, checkpoints and prior verification limitations. See `docs/daily-token-recovery.md` and `VALIDATION-0.8.44.md` for tested scope.

## Prior release documentation and retained limitations

# HermesDevDesk 0.8.43 — OAuth preview

- Adds a separate File > ChatGPT account (OAuth) path for official Sign in with ChatGPT plan usage. Existing company model registration, editing, selection, URL/token storage and inference implementations are preserved.
- Includes PKCE/state/nonce and signed identity validation, account-specific protected storage, model catalog, refresh/sign-out and pre-browser cancellation/retry handling.
- Synthetic verification: 549 regression checks and 8 programmatic OAuth WPF checks passed locally. These are not real account or model entitlement tests.
- NOT VERIFIED: actual ChatGPT login/consent, live account-specific model availability, real model inference/stream completion, usage-limit handling and live token-expiry recovery. No real account credentials or company API were used.
- KNOWN BASELINE FAILURE: company provider UI assertion for HTTP 404 display still fails when a nonempty error body omits the status code from the display string. HTTP failure is recorded internally and model settings are preserved. Neither company implementation nor its assertion was changed to hide this failure.
- ADDITIONAL BASELINE TEST LIMITATION: the full installer UI suite fails its installed-app smoke because ShellChecks still expects progress/tool details expanded by default, while command details intentionally default collapsed. The preserved pre-OAuth 0.8.42 app reproduces the identical assertion. The original shell assertion is unchanged. Actual isolated-installed OAuth (8) and company settings (22) checks pass; full installer UI-suite success is not claimed.
- KNOWN CONTINUATION LIMITATION: the prior release continuation integration test failed at its first command around the default 30-second command boundary (run 41955509592). The old receipt text parser could omit a stored exit code from diagnostics. Exact cause and reliable long-running continuation remain unverified; this release does not claim that test passed or remove the command policy.
- This preview does not import ChatGPT conversations/memory, change subscriptions, purchase credits, bypass account policy or silently switch billing/providers. OAuth changes credentials; inference uses the official Responses API. Read the consent screen and account-specific app limits.
- User installations, settings and history were not replaced during preparation. Installer tests use isolated fixture destinations.

## Previous version documentation

# Hermes DevDesk 0.8.41

## 실행 기록 확인 (0.8.41)

프로세스에서 **실행 기록 확인**을 열면 미확인 실행과 보존 응답·저장 오류·대조 이력을 볼 수 있습니다. **수신 응답과 대조 · 실행하지 않음**은 같은 실행의 정확한 호스트 응답이 있는 경우에만 기록을 복원합니다. 업무 목표 완료를 판정하거나 작업을 자동 재개하지 않습니다. 응답이 없으면 사용자 확인만으로 완료/실패 처리하거나 다시 실행하지 않습니다. 사용자 중지·승인·외부 제한은 별도로 확인해야 합니다.

별도 업무 PC에서 발생한 접근 거부의 실제 원인은 미확정입니다. 권한을 자동 변경하지 않으며 기존 미확인 기록을 삭제하지 않습니다.

## 완료까지 이어가기와 도구 횟수 상한 제거

앱 내부의 단계별 도구 호출 횟수 상한을 제거했습니다. 호출 횟수는 계측에만 사용합니다. 정상 진척이 있으면 기본 시간·회차 단계는 체크포인트를 남기고 자동으로 이어갑니다. 사용자가 선택한 확인 한도, 취소, 동일 실패·무진행 감지, 승인·인증·권한·공급자의 실제 한도는 유지합니다.

복수 요구는 완료 조건·의존관계·우선순위가 있는 저장 작업 항목으로 나눠 실행하고 산출물·출력·전달 조건을 검증합니다. 진행 중 추가 요구를 보존·통합하고 취소·대체는 명시적으로 선택했을 때만 적용합니다. 재시작 후 같은 유효한 연결에서 체크포인트를 복원하며, 완료된 실행 ID는 결과를 재사용합니다. 결과 미확인 부작용은 자동 반복하지 않고 확인이 필요한 상태로 남깁니다. 프로세스 패널에서 항목별 상태와 검증 기록을 확인할 수 있습니다.


0.8.37 로컬 빌드: 진행 요약 표시를 끄면 도구 카드도 숨깁니다. 오류·승인·최종 답변은 유지하며 다시 켜면 기록을 복구해 표시합니다. 정상 도구 카드의 헤더까지 숨기고, 다시 켜면 기존 표시와 명령 펼침 상태를 복원합니다.

## 대화 전체 제목 표시와 복사

열린 대화의 상단 제목은 줄바꿈으로 표시하며 ‘제목 펼치기’로 전체를 스크롤해서 읽을 수 있습니다. ‘제목 복사’는 저장된 전체 제목을 복사합니다. 새 대화의 자동 제목은 첫 요청을 45자로 잘라 저장하지 않습니다. 목록·탭의 간결한 표시는 유지합니다. 이전 버전에서 이미 잘라 저장한 제목은 자동 복원하지 않습니다.


## 명령 상세 기본 접힘

명령 실행·출력·결과의 상세는 기본 접힘입니다. 접힌 헤더에는 기존 출처·상태 요약을 유지하며, 사용자가 펼친 항목은 출력 갱신·대화 전환·페이징 때 다시 강제로 접히지 않습니다. 전체 진행 보고 표시 토글과 별개이며 원문·명령 결과는 보존합니다. 새 앱 창에서 저장 대화를 열면 기본 접힘으로 시작합니다.


## 출처가 분명한 진행 보고와 제한된 실행 단계

- 진행 요약 표시를 켜거나 끌 수 있고 선택을 저장합니다. 숨겨도 원문과 답변은 보존합니다.
- 모델 발화에는 응답에서 관측한 `[모델명]`을 표시합니다. 요청 별칭이 다르면 함께 표시하고 응답 모델명이 없으면 미확인으로 남깁니다. 앱 보고는 `[Hermes]`, 도구 결과는 도구 출처로 구분합니다.
- `[분석]`, `[중간보고]`, `[에러원인]`, `[검증]`, `[입력 필요]`를 앱 상태와 출처에 맞춰 표시합니다. 도구의 `[완료]`는 해당 호출 종료이며 전체 목표의 독립 검증을 뜻하지 않습니다. 모델이 쓴 태그로 앱 상태를 바꾸지 않습니다.
- 자동 계속 실행의 도구 호출 횟수 상한은 없습니다. 기본 시간·회차 내부 단계는 진척을 확인해 자동으로 이어가며, 사용자 지정 확인 한도와 실제 외부 차단은 유지합니다.
- 새 실행 근거·파일 변경 없이 반복되는 턴을 감지해 중간보고와 재개 지점을 남깁니다. 예산 도달은 완료가 아니며 프로세스 패널의 ‘조건 확인 후 재개’으로 명시적으로 재개합니다.
- 요청 헤더·첫 유효 출력·전체 시간, 도구 대기/처리와 자동 대기를 본문 없는 수치로 기록합니다. 로컬 heartbeat는 새 진전으로 취급하지 않습니다. 회사 모델의 실측 성능 향상은 주장하지 않습니다.


## [이전 버전 v0.8.44 설치 파일](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.44/HermesDevDesk-0.8.44-win-x64-Setup.exe)

Windows 64비트용 설치 프로그램입니다. 위 링크를 누르면 설치 파일 다운로드가 시작됩니다.

[설치 없이 실행하는 포터블 ZIP](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.44/HermesDevDesk-0.8.44-win-x64-Portable.zip) · [최신 릴리스 보기](https://github.com/jhham0322/HermesDevDesk/releases/latest)

---

Office 추가 기능 자동 로드: 설치 시 로그인 자동 시작을 등록하며 Hermes 창을 닫아도 Office 실행을 감지합니다. 등록된 COM/VSTO·Excel XLL/XLA/XLAM·Word 템플릿·PowerPoint PPA/PPAM 추가 기능을 로드합니다. **Office 연동** 탭에서 상태·오류 RAG 확인과 자동 로드 중지가 가능합니다. 회사 정책으로 차단된 모듈이나 누락된 파일은 실패 원인을 표시합니다. 웹 스토어 작업창 추가 기능은 이 COM 자동 로드 대상에 포함되지 않습니다.

Hermes는 추가 OS 샌드박스를 적용하지 않습니다. AI 작업, 자동 계속 실행, 대화 분기와 수동 명령은 현재 Windows 계정 권한으로 실행합니다. 기존 읽기 전용/프로젝트 쓰기 선택도 추가 샌드박스를 켜지 않습니다. 회사 모델 서버의 설정은 변경하지 않습니다.

# 공통 브라우저 · 0.8.28

브라우저 탭은 여러 채팅에서 공통으로 사용합니다. 실행 중인 채팅이 쓰는 탭은 다른 채팅의 목록과 화면에서 숨기고, 다른 채팅은 비어 있는 탭을 사용합니다. 완료·중단 후 같은 열린 페이지를 공통 목록에 돌려놓습니다. 자동 루프와 승인 대기 중에도 사용권은 유지합니다. 표시된 탭을 닫거나 채팅을 삭제해도 다른 채팅이 사용 중인 탭은 닫지 않습니다.

# 작업 완료 루프 · 0.8.27

입력창의 **완료까지 계속 실행**을 켜고 요청하면 완료 검증 보고까지 자동 계속합니다. 상단 **프로세스**에서 전체 작업 프로세스의 목표·회차·상태를 보고 선택한 프로세스를 종료할 수 있습니다. 승인·외부 입력·연결 복구가 필요하면 상태와 사유를 표시하며 앱 종료 후 자동 재실행하지 않습니다.

**업무·실행 RAG → 오류 목록 / 개선 방법 목록**에서 프로젝트별 오류 횟수·해결 상태·메모와 성공 근거가 연결된 개선 방법을 관리합니다. 같은 오류 두 번부터 RAG 대안을 자동 전달하고 동일 방법의 세 번째 실행을 막습니다. 대안 선택·실행·업무 결과 검증은 선택 모델이 수행합니다. 완료 보고에는 현재 프로세스의 성공 도구 근거를 요구하며, 단순 응답 작업은 전달한 답변을 검증 보고합니다.

# Hermes DevDesk 0.8.23

설치 시 이전 앱·엔진과 설치 파일 점유 프로세스를 강제 종료하고 기존 설치 폴더를 완전히 교체합니다. 읽기 전용·추가·수정 파일도 제거하며, 채팅 이력과 모델 설정은 설치 폴더 밖에서 보존합니다.

일반 채팅의 새 메시지는 매번 새 엔진 세션에서 **현재 메시지와 이번 첨부만** 전달합니다. 이전 대화와 RAG 기록을 자동으로 붙이지 않습니다. 화면의 대화는 보관하며, 진행 중인 요청은 그 요청에서 발생한 도구 호출·결과 문맥을 유지합니다. 과거 방법은 필요한 경우 hermes_memory 검색으로 조회합니다.

현재 목록에 없는 과거 도구 호출·결과는 참고 기록으로 자동 복구하고, 현재 도구에서 가능한 대안을 선택해 사용자 요청을 계속하도록 안내합니다. 기록의 이미지·사용자 지시를 보존하고 완료된 작업을 다시 실행하지 않도록 합니다. 현재 도구를 사용할 수 없는 경우에만 필요한 기능을 구체적으로 설명합니다.

브라우저 위의 **도구 숨기기 / 도구 표시**로 탭·주소·탐색·추가 기능·상태 표시를 한 번에 접고 펼칩니다. 숨김 상태를 저장하며 현재 웹페이지는 그대로 유지합니다.

과거 대화의 도구가 현재 목록에서 빠져도 Anthropic 변환 요청을 계속합니다. 서버가 HTTP 429·503·529로 거절하면 최대 2회 재시도하며, 계속 실패하면 서버 오류 원문을 유지합니다. 성공한 응답의 스트림이나 네트워크 오류는 자동 재전송하지 않습니다.

모델 생성 요청의 10분 제한, Chat 스트림 무응답 2분 제한 및 연결 확인의 15초/60초 제한을 제거했습니다. 사용자가 중단하거나 연결이 종료될 때까지 기다립니다. 대기 중 내부 엔진 스트림은 진행 이벤트로 유지합니다. 외부 서버 오류 상태·본문과 네트워크 오류 문구는 원문을 표시하고, 앱이 만든 오류만 **[HERMES_ERROR]**로 표시합니다(등록된 비밀값은 계속 가립니다).

내장 브라우저에서 **+ 새 탭**으로 최대 10개(전체 채팅 합계)를 열 수 있습니다. 각 탭의 × 또는 **현재 탭 닫기 / 모든 탭 닫기**로 종료합니다. 탭은 채팅별로 구분되며, 북마크·캡처·로컬 HTTP·브라우저 도구 설정은 **브라우저 추가 기능**을 펼쳐 사용합니다.

모델 관리 화면 위쪽의 **새 모델**로 연결을 추가하고, 목록에서 선택한 모델을 수정·삭제할 수 있습니다. 저장 후 및 설정을 다시 열 때 선택 상태를 유지하며, 마지막 모델을 삭제한 뒤에도 새 모델을 추가할 수 있습니다.

로컬 개발 서버는 `localhost:3020`처럼 입력하면 `http://localhost:3020`으로 엽니다. 브라우저의 **로컬 개발 모드 · HTTP / 개발 인증서**는 기본 활성화되며 localhost·127.0.0.1·::1에만 적용됩니다. HTTPS를 지원하지 않는 로컬 개발 포트는 HTTP로 한 번 재접속하고, 자체 서명 개발 인증서를 허용합니다. 모드를 끄면 세션 인증서 허용 캐시도 지웁니다. **로컬 HTTP로 열기**로 같은 포트·경로를 직접 다시 열 수도 있습니다. 외부 도메인·LAN 주소·SSO 계정 접근 권한에는 예외를 적용하지 않습니다.

내장 브라우저 주소창 바로 위에 **← 이전 / 다음 → / 새로고침 / 개발자 도구(F12)**를 표시합니다. 방문 기록에 따라 이전·다음 버튼을 활성화하고, 개발자 도구는 WebView2의 Elements·Console·Network 디버그 창을 엽니다.

**업무·명령·도구 RAG**는 필요한 경우 hermes_memory로 검색합니다. 새 채팅·추가 지시·도구 결과에 과거 기록을 자동 첨부하지 않습니다. 연결된 모델들은 같은 프로젝트의 로컬 지식을 공유하며 별도 사용 명령이 필요하지 않습니다. SQLite DB는 앱 데이터 폴더의 `knowledge/execution-memory.db`에 보관하므로 재설치 후에도 유지됩니다. FTS5/BM25와 한국어 2글자 검색어를 사용하고 외부 임베딩 서버는 필요하지 않습니다.

에이전트 명령은 `hermes_command`로 실행합니다. 같은 채팅에서 같은 방법·오류가 2회 반복되면 다음 동일 실행을 차단하고 원인 확인·다른 접근과 RAG 검색을 안내합니다. 브라우저·컴퓨터·내장 MCP에도 반복 검사와 실행 기록을 적용합니다. 명령은 기존 권한과 공식 sandbox를 유지하며 한 번에 최대 120초입니다.

성공 실행은 자동으로 방법 저장소를 갱신합니다. `hermes_memory`로 검색하고 실제 성공 근거를 인용해 개선 설명을 개정할 수 있습니다. 업무 완료 시 목적·관찰된 실행 절차·실패·산출물 보고를 자동 정리합니다. `workflow.report`는 모델이 작성한 완료 보고이며 업무 목표 검증과 구분합니다. 컴퓨터 제어는 의미 있는 대상·동작을 기록하고 기존 좌표·스냅샷 ID·입력한 문자를 재사용하지 않습니다.

오른쪽 **업무·실행 RAG** 탭에서 방법 검색, 최근 실행 기록, 설명 수정·삭제를 지원합니다. 저장된 내용은 실행 근거를 가진 참고 자료이며 현재 사용자의 지시·권한을 바꾸지 않습니다. 일반 채팅은 새 메시지마다 새 엔진 세션으로 전환하며, 과거 대화 기록은 앱 화면에만 보관합니다.

0.8.9: 긴 대화의 화면을 40개 메시지 단위로 유지하고 이전/다음 기록과 최신 메시지로 이동할 수 있습니다. 메시지 추가 시 기존 화면을 재사용하며, 본문 문단을 하나의 텍스트 컨트롤로 묶고 접힌 도구 결과는 펼칠 때 렌더링합니다. 스트리밍 이력 저장은 2초 간격으로 묶고 완료·종료 시 저장합니다.

연결 설정에서 **새 모델 / 저장 / 선택 모델 삭제**로 모델을 관리합니다. 각 모델은 **모델명, 모델 URL, 토큰**을 독립 저장합니다. 기본은 Chat Completions부터 확인하며 Claude Messages와 Responses도 지원합니다. 전체 API URL을 입력하면 해당 방식을 사용합니다. 인증은 Bearer 토큰입니다. URL은 base URL, `/v1`, 완전한 `/v1/messages` 모두 지원합니다. 고급 설정에서 다른 지원 프로토콜이나 `x-api-key` 인증을 지정할 수 있습니다. 전송 시 선택 모델의 URL·토큰을 적용하고 연결이 바뀌면 엔진을 다시 연결합니다. 실행 중인 요청은 중단 후 모델을 바꿉니다.

**JSON 내보내기 / JSON 가져오기**는 모델별 연결을 옮깁니다. 가져오기는 같은 모델명을 갱신하고 다른 모델은 추가합니다. JSON에는 토큰 원문이 포함됩니다. 앱 내부 저장은 Windows 사용자 DPAPI 보호를 유지합니다. 세 필드만 있는 JSON도 가져올 수 있습니다:

```json
[
  {
    "ModelName": "your-model-name",
    "ModelUrl": "https://your-company.example/v1/messages",
    "Token": "your-token-value"
  }
]
```

로컬 검증은 합성 토큰과 로컬 서버만 사용했습니다. 공식 엔진으로 동일 채팅에서 A → B → A의 서버·모델·인증 전환을 확인했습니다. 5,001개 메시지의 WPF 검사에서 화면 컨트롤은 40개, 추가 렌더링은 약 7ms였습니다(이 PC의 측정값).

[이전 버전 v0.8.44 설치 파일](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.44/HermesDevDesk-0.8.44-win-x64-Setup.exe) · [Portable ZIP](https://github.com/jhham0322/HermesDevDesk/releases/download/v0.8.44/HermesDevDesk-0.8.44-win-x64-Portable.zip) · [최신 릴리스](https://github.com/jhham0322/HermesDevDesk/releases/latest)

0.8.18은 Chat API의 답변 조각을 즉시 전달합니다. 이전 구현은 Chat 요청을 비스트리밍으로 보내고 응답 전체를 기다리다가 4분 제한으로 실패할 수 있었습니다. 서버의 일시적인 지연이나 대기열도 시간 초과 원인이 될 수 있으므로 외부 장애로 단정하지 않습니다. 실행 요청은 `messages`의 텍스트를 문자열로 전달하고 `max_tokens`를 사용하며 불필요한 `parallel_tool_calls`를 보내지 않습니다. 실제 에이전트·도구 호출·후속 답변까지 스트리밍으로 검증합니다.

설치 경로는 항상 `%LOCALAPPDATA%\Programs\HermesDevDesk\App`입니다. 새 설치본을 임시 폴더에서 검증한 뒤 기존 App 폴더를 전체 교체하므로 이전 앱 파일과 별도 파일이 남지 않습니다. 채팅 이력·모델 설정·토큰은 설치 폴더 밖에서 보존합니다. 예전 버전별 설치 폴더는 자동 정리하고 바로가기를 고정 App 경로로 갱신합니다.


오른쪽 패널을 드래그해 조정한 폭을 저장합니다. 창 크기 변경·새로고침·도구 패널 재열기 중 기본 폭으로 되돌리지 않으며, 앱 재실행 후 폭과 선택 탭을 복원합니다. 기존의 700px 상한도 제거했습니다.

내장 브라우저는 마지막 주소를 앱 전체와 채팅별로 저장합니다. **북마크** 버튼으로 추가·해제하고 **북마크 목록 / 방문 기록**에서 검색·열기·삭제할 수 있습니다. 최근 방문 주소는 최대 500개를 보관합니다. **비밀번호 저장 · 자동완성**은 WebView2의 앱 전용 프로필을 사용하며 사이트와 런타임 정책에 따라 저장 확인이 표시됩니다. 비밀번호를 앱 JSON이나 채팅으로 복사하지 않습니다.

**요소 소스 선택**을 누른 뒤 페이지의 원하는 부분을 클릭하면 해당 요소의 HTML이 채팅에 표시됩니다. **선택 소스 첨부**로 AI 입력에 넣고 전송할 수 있습니다. 표시되는 것은 현재 렌더링된 DOM이며 원본 React·서버 소스는 아닙니다. 입력 필드 값은 제외하며, iframe 내부 요소 선택은 지원하지 않습니다.

내장 브라우저의 **전체 캡처 · AI 첨부** 버튼으로 현재 로드된 페이지를 스크롤 아래까지 PNG로 저장하고 AI 입력에 첨부할 수 있습니다. 긴 페이지는 글자가 지나치게 작아지지 않도록 위에서 아래 순서의 이미지로 나눕니다. 전송 버튼을 누르면 선택한 모델에 이미지로 전달됩니다. 원본 PNG는 프로젝트의 `.hermes-captures`에 보관합니다.

AI도 `hermes_browser`의 `screenshot` 동작으로 페이지 전체를 직접 캡처하고 이미지와 원본 경로를 받아 사용할 수 있습니다. `fullPage=false`는 현재 보이는 영역만 캡처합니다. 전체 캡처는 현재 로드된 문서에 대해 한 변 32767px, 합계 64MP까지 지원합니다. 지연 로딩되어 아직 생성되지 않은 내용이나 별도 스크롤 영역 내부의 전체 내용까지 자동 수집한다고 주장하지 않습니다.

이전 버전의 이미지·파일 첨부, 공개 진행 요약, 전체 권한 기본값과 로컬 API 오류 처리 개선을 포함합니다. Windows 릴리스는 태그 소스에서 빌드하고 회귀·공식 엔진 연동·설치 파일 SHA256·공개 페이로드 검사를 통과한 뒤 게시합니다. 실제 회사 서버나 유료 모델은 검증에 사용하지 않았습니다.

설치 완료 후 기본 설치 위치의 소유권 확인된 이전 앱 버전을 자동 제거하고 시작 메뉴 바로가기를 새 버전으로 갱신합니다. 채팅 이력·모델 설정·토큰·브라우저 프로필은 설치 폴더 밖에 보존합니다. 고정 App 폴더의 내용은 재설치 시 모두 교체하고, 소유권이 확인된 예전 버전별 설치 폴더는 추가 파일까지 전체 제거합니다. 실행 중인 이전 앱과 설치 파일 점유 프로세스를 종료하고 읽기 전용·수정된 앱 파일도 교체합니다.
