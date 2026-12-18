# Manager 2.0.5 정식 승격

2026-12-18 Codex가 Windows 11 Pro 10.0.26300 x64에서 [Manager 2.0.5-test.1](https://github.com/RoBIM-tech/RoBIM-Add-in-Manager/releases/tag/v2.0.5-test.1) 커밋 b2960bd를 검증했다. 정식 버전은 Manager와 Setup의 제품 버전 및 문서만 변경한다.

- Manager 306/306 검사와 임시 설치, 재설치, 화면 렌더링 및 제거 통과.
- tests/test-manager-update-restart.ps1이 임시 설치본의 UI 진입점을 테스트 코드로 대체하고 실제 Manager.Core의 Launch와 Apply를 호출했다. 모의 ZIP 검증과 적용, 재시작 확인을 통과했다.
- 도우미 폴더 구성으로 실제 배포 실행 파일의 런타임 확인이 .NET 10.0.9 x64에서 성공했다.
- 배포 파일 7개와 패치 내부 13개 파일의 SHA-256 일치를 확인했다. TEST 공개 후 실제 GitHub 조회에서 2.0.4 정식 기준으로 TEST 권한이 있는 경우에만 2.0.5-test.1이 선택 항목에 나타났다.
- 현재 사용자 설치본 변경 및 실제 도구 교체는 수행하지 않았다. 2.0.4 계열 기존 코드에는 자체 업데이트 오류가 남아 있으므로 전체 Setup으로 전환해야 한다.
