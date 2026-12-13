# 채팅의 로컬 이미지 결과

이미지 생성 도구가 작업 프로젝트 아래에 실제 이미지 파일을 저장했다면, 완료된 에이전트 답변에 해당 경로를 한 줄에 따로 적어 채팅 안에 표시할 수 있습니다.

- 예: `![결과](<artifacts/sample output.png>)`, `[결과](artifacts/sample.jpg)`, 또는 한 줄짜리 로컬 파일 경로
- 지원: PNG, JPEG, Windows에서 WebP 디코더가 사용 가능한 경우 WebP
- 한 답변에서 최대 3개, 원본 12 MiB 또는 3,200만 픽셀 이하, 미리보기 긴 변 640 픽셀 이하
- 프로젝트 밖 경로, 네트워크 드라이브·주소, 링크/접합점, 비밀 폴더, 실제 형식이 다른 파일은 자동으로 열지 않습니다.
- 실제 파일이 없거나 열 수 없으면 기존 텍스트·링크로 남습니다. 자동 외부 다운로드나 생성 기능은 추가하지 않았습니다. Qwen 텍스트 모델만으로 이미지가 생성되는 것은 아닙니다.
Each thumbnail has a keyboard-accessible in-app viewer button. Opening it revalidates the same project path and displays a larger preview (up to 1,600 pixels), without opening a browser, shell, or external image app. Escape or Close returns to the same chat.
