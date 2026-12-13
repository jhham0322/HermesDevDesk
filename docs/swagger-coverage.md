# Swagger 검사: 로컬 문서 비교

API 체커 → **Swagger 검사**. 전달받은 OpenAPI 계약과 Swagger 내보내기를 각각 JSON으로 붙여넣거나 로컬 UTF-8 JSON 파일을 고릅니다. 주소를 열거나 테스트를 다시 실행하지 않습니다. 입력은 창을 닫으면 삭제되며 보고서는 파일로 저장하지 않습니다.

- 범위: OpenAPI 3.0/3.1, 템플릿이 포함된 정확한 메서드·경로, query/path/header의 위치·필수 여부·타입, 단일 application/json 본문(필수, 중첩 properties/items의 필수·타입), 명시한 HTTP 응답 코드. 헤더 이름은 대소문자를 무시합니다. 현재 입력별 한도는 192,000자, JSON 6,000노드입니다.
- 범위 외 또는 불완전: Swagger 2.0, YAML, 서버 주소, 보안 규칙, 링크, callbacks, 외부 참조, 경로 항목 참조, default 및 범위 응답, 복합·조건부 스키마. 추정으로 일치시키지 않습니다. 응답 본문 전체의 동등성을 검사하지 않습니다.
- 로그는 선택입니다. 요청·응답 원문, API 키, 실제 쿠키·토큰은 넣지 마세요. 아래 합성 레코드 형식을 사용합니다. 기록마다 문서에 선언된 기대 HTTP 상태와 실제 상태를 구분하고, 업무 결과를 검증했다면 기대 및 관측 비민감 업무 코드도 분리합니다. 중복·모순되는 관측은 성공으로 합치지 않습니다.
- 기록이 없거나 일치하는 명시적 근거가 없으면 **미검증**입니다. 선언과 실제 결과가 맞는 기록을 가져온 경우에만 **정상 확인**으로 표시합니다. 이는 앱이 해당 서버에 접속했다는 뜻이 아닙니다.

      [{"method":"POST","route":"/items/{id}","expectedHttp":200,"observedHttp":200,"businessCheck":"passed","expectedBusiness":"OK","observedBusiness":"OK"}]

업무 코드가 없고 해당 사항이 없는 테스트만 `"businessCheck":"not-applicable"`을 사용합니다. 명시된 응답 스키마의 `code`/`businessCode`가 있으면 해당 없음으로 통과하지 않습니다.
