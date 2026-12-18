# Manager 2.0.4 정식 승격

[2.0.4-test.2](https://github.com/RoBIM-tech/RoBIM-Add-in-Manager/releases/tag/v2.0.4-test.2)의 기능 코드를 유지한다. Manager와 Setup 제품 버전을 2.0.4로 맞추고 기존 TEST 릴리스는 유지한다. Revit Host 및 CAD Loader 변경은 없다.

## 기준 TEST 검증

2026-12-18 Codex가 Windows 11 Pro 10.0.26300 x64에서 Manager 2.0.4-test.2+64c2eda를 검증했다. Manager 테스트 304/304 통과. 승인 조회 시간 초과 후 복구, 연속 시간 초과, 팀 권한 재확인, 인증 철회는 모의 응답으로 검증했다. 임시 경로에서 설치, 재설치, 설치된 Windows 앱의 WPF 화면 렌더링, 제거 및 외부 파일 보존을 확인했다.

렌더링 결과 PNG의 SHA-256은 8AA16AF573A273B92DF532A6DC72007BF926B1D251E14DEC52ACC74956AB0632이다. 실제 GitHub 브라우저 최초 승인 및 사용자 PC의 기존 설치본 업데이트는 이 검증에 포함되지 않는다.
