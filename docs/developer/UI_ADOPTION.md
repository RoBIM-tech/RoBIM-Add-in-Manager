# Manager 제거 화면 적용 현황

preview.44 작업본: Windows 제거 확인 후 개인 설정 삭제/유지/취소를 Windows 기본 TaskDialog로 제공한다. 유지가 기본 포커스이며 삭제와 유지 모두 도구·연결·검색 결과·다운로드·백업을 정리한다. 실행 중 프로그램 안내는 재시도/취소 MessageBox다. 취소/닫기는 정리 시작 전 중단하고 실행 상태 무시나 강제 종료를 제공하지 않는다.

기존 Manager 기능 창·리본·공용 UI 라이브러리는 변경하지 않는다. 이는 Windows 설치 제거 화면이며 CAD/Revit 기능 창의 공용 WPF/WinForms 디자인 전환으로 기록하지 않는다. 빌드/엔진 검사는 최종 보고와 UNINSTALL.md를 참조한다. 실제 Windows 화면 조작과 호스트 종료 후 재시도 검증은 미수행이다.


## preview.45 로그인/설정

기존 WinForms 설정 페이지에 자동 로그인·Windows 자동 시작·로그아웃을 추가하고 알림 영역 메뉴를 제공합니다. Windows 정상 환경 가상 계정 UI 검사 4개와 렌더를 통과했습니다. 실제 브라우저 로그인·Windows 재로그인·호스트 실제 리본 변경은 미검증입니다.


## preview.46 로그인 전용 화면

별도 로그인 패널이 브랜드/사이드바/도구 영역을 가립니다. GitHub 로그인·저장 계정 로그인·자동 로그인 선택과 상태 안내를 표시합니다. 성공 시 Revit 도구 홈, 로그아웃 시 로그인 화면으로 전환합니다. 기존 Manager 글꼴/색상/버튼 스타일을 사용합니다. 정상 Windows에서 UI 7개 검사와 렌더 확인을 통과했습니다. Host/CAD Reload의 실제 세션 실행은 미검증입니다.

## preview.48 계정 설정 정리

기본 화면은 현재 계정·자동 로그인·자동 시작과 계정 변경/로그아웃을 제공합니다. 저장 계정 선택과 다른 계정 로그인은 계정 변경 영역, PAT/작업 기록/이전 pyRevit 관리는 고급 설정 영역에서만 표시합니다. NativeOnly에서는 이전 pyRevit 관리가 숨겨집니다. 기존 글꼴·색상·버튼 스타일을 유지하며 새로운 공용 UI 패키지는 추가하지 않았습니다. 정상 Windows에서 UI 6개와 팀 인증 회귀 7개를 통과하고 기본/고급 화면을 확인했습니다.


2026-10-28 실제 PC 적용: 최종 self-contained 실행 파일의 UI 6개와 로그인 잠금 회귀 7개를 재확인하고 Windows Setup으로 preview.47에서 preview.48로 업데이트했습니다. 설치/Native/CAD 상태 JSON과 Revit 리본 파일의 해시 및 Windows 자동 시작 설정이 유지됐습니다. 일반 Windows의 설치 버전·실행 프로세스와 팀 권한 Pipe 응답을 별도로 확인했습니다. GitHub Release 게시/기본 브랜치 반영은 수행하지 않았습니다.


## 팀별 정식·TEST 권한 — 2026-10-28

Manager 1.0.0-preview.49 / Revit Host 1.0.0-preview.7 / CAD Loader 1.0.1-test.3 / RoBIM.Access.Core [0.1.0-test.4]부터 적용합니다. 이전의 robim 단일 팀 정책보다 이 정책이 우선합니다.

| GitHub 팀 | Manager와 지원 호스트에서 허용하는 도구 |
| --- | --- |
| RoBIM-tech/robim | 정식(stable) |
| RoBIM-tech/robim-test | 정식 + TEST |
| RoBIM-tech/robim-dev | 정식 + TEST; 저장소 쓰기 권한은 개별 저장소에서 별도로 부여 |
| RoBIM-tech/robim-admin | 정식 + TEST; 관리자 구성원은 gagaggan |

네 팀 중 활성 멤버십 하나가 있어야 사용합니다. 여러 팀 소속이면 admin → dev → test → 일반 사용자 순으로 표시합니다. 상위 역할은 robim 팀의 중복 가입을 요구하지 않습니다. GitHub 초대 수락 전의 pending 상태는 허용하지 않습니다. 저장소 Admin 권한과 앱의 팀 역할은 별개입니다.

일반 사용자는 TEST 메뉴·권유·설치·다운로드·실행을 사용할 수 없습니다. 같은 도구의 검증된 정식 Release가 있으면 정식 버전을 제시합니다. 기존 TEST 설치의 제거는 허용하며 TEST 캐시를 정식으로 재표시하지 않습니다. 알 수 없는 배포 구분은 관리자도 실행하지 못합니다. 패키지 내부의 실제 모듈별 배포 정보를 확인하며 카드 문구만으로 허용하지 않습니다.

Manager는 시작/2분 주기 GitHub 멤버십 조회, 최대 3분 유효 상태를 유지합니다. TEST 팀 조회 실패는 TEST를 허용하지 않지만 별도로 확인한 robim 정식 권한은 유지합니다. 로그아웃·종료·권한 만료는 실행을 잠급니다. 현재 사용자 전용 Named Pipe v2는 stable/test 비트만 전달하고 토큰을 호스트에 넘기지 않습니다. Host/Loader는 1초마다 조회하고 3초 만료 및 명령 실행 직전 재검사를 적용합니다. 구형 v1 호스트는 새 Manager에서 권한을 받을 수 없으므로 세 제품을 함께 업데이트하고 Revit/CAD를 재시작해야 합니다.

로그인 전 첫 화면과 자동 로그인/시작 정책은 유지합니다. 로그인 전에도 정확한 Reload와 Manager 열기 명령은 사용할 수 있습니다. 실제 기능 명령에는 이 예외를 적용하지 않습니다. 사용자 리본·도구 선택·기존 설치 ID는 유지합니다.

이는 Manager와 정식 Host/Loader가 적용하는 권한입니다. GitHub는 같은 저장소의 Release별 다운로드 권한을 나누지 않으므로 저장소 Read 구성원은 GitHub에서 직접 TEST 파일을 받을 수 있습니다. 중계 서버는 도입하지 않았으며 변조된 실행 파일이나 직접 로드까지 통제한다고 설명하지 않습니다.

검증: Manager 엔진 233개, 정상 Windows 역할 UI 19개·계정 UI 6개·Named Pipe 14개가 통과했습니다. SDK 빌드와 실제 Revit/CAD 모델 명령 검증은 구분합니다. 실제 일반 사용자 계정 및 모델/DWG에서의 실행 검증은 미수행입니다. 기본 브랜치 병합과 정식 승격은 별도입니다.

## 자동 결합 모델리스 TEST 전달 · Manager 1.0.0-preview.50

Revit Host 1.0.0-preview.8을 동봉해 자동 결합 0.1.0-test.2의 모델리스 창과 행 선택을 지원합니다. Manager 기능 로직·권한/로그인·CAD 패키지·사용자 선택/리본은 변경하지 않습니다. Host 교체에는 Revit 종료·재시작이 필요합니다. 새 Manager 설치 후 자동 결합 카드를 새로고침하고 TEST 업데이트를 설치합니다. 창에서 뷰를 바꾸거나 모델을 수정해도 결과표를 유지합니다.

로컬 빌드/임시 설치 검증과 실제 PC 설치·Revit 모델 명령 검증은 구분합니다. 배포 근거는 docs/developer/MODELESS_TEST_DELIVERY_20261028.md에 기록합니다.


## preview.51

Git 없는 기기 인증창, Manager 자동 업데이트 설정/상태, Navisworks 빈 목록을 추가합니다. 기존 Manager 카드/설정 스타일과 Windows 기본 제목 표시줄을 유지합니다. .NET 검사는 버튼 없이 Setup 및 기능 설치 과정에 통합합니다. UI 렌더·인증·실제 설치 검증은 각각 별도 기록합니다.


preview.52: 도구 메뉴와 페이지 제목의 Revit 독립 Add-in을 Revit으로 표시합니다. 내부 모듈·명령·설치 ID와 동작은 유지합니다.


프로그램별 리본 편집: 왼쪽 Revit·AutoCAD·Navisworks 아래에 각각 리본 편집을 둡니다. Revit은 기존 탭/패널/묶음 편집과 자동 적용을, AutoCAD는 기존 CAD 구성의 버튼 이름/패널/순서와 CAD Reload 준비를 사용합니다. CAD 구성을 Revit 리본 파일에 저장하거나 Revit 적용을 호출하지 않습니다. Navisworks는 등록 도구가 없어 편집할 버튼이 없음을 표시합니다. Navisworks 저장·호스트 적용을 지원한다고 표시하지 않습니다.


설정의 Manager 업데이트 확인은 현재/최신 버전 정보만 확인합니다. 새 버전이 있으면 Manager 업데이트 버튼을 표시하며 사용자가 선택하면 검증한 Setup을 준비합니다. 자동 업데이트를 꺼도 수동 확인·설치를 사용할 수 있고, Portable은 배포 페이지를 엽니다.


리본 결과 확인은 현재 Revit PID/시작 시각의 요청 ID와 일치한 응답만 적용 완료로 표시합니다. 이전 세션·이전 요청의 applied는 현재 성공으로 표시하지 않습니다. TEST/정식 전환은 같은 native module/command ID의 저장 배치를 보존해야 하며 별도 실제 호스트 적용 확인이 필요합니다.

## Preview 53: Revit 리본 연결 복구

리본 편집 위의 **Revit 연결 설치 / 업데이트**는 독립 Revit 연결을 설치하거나 Manager에 동봉된 검증 버전으로 갱신합니다. Revit에서 작업을 저장하고 종료한 뒤 실행하고, 다시 Revit을 시작하면 저장한 배치를 자동 적용합니다. 연결을 갱신해도 도구 선택과 리본 배치는 유지합니다.

독립 모드의 Revit 적용은 설치된 연결과 동봉 패키지의 실제 파일 해시를 비교합니다. 연결이 오래된 채로 Revit이 실행 중이면 적용 완료로 표시하지 않고 연결 업데이트 절차를 안내합니다. Revit이 종료되어 있으면 적용 요청 과정에서 연결을 먼저 설치/갱신합니다. 실행 중 Revit의 연결 DLL을 교체하거나 Revit을 강제 종료하지 않습니다.

## Preview 54: Native 전용 Manager 업데이트

Revit 도구·검색·새 설치·리본은 독립 C# Add-in만 사용합니다. pyRevit 메뉴와 연결 신규 설치는 제공하지 않으며, 기존 소유 잔여 설치가 있으면 설정의 고급 항목에서 백업 후 제거할 수 있습니다. 업데이트 자체는 이전 pyRevit 파일이나 사용자 리본을 자동 삭제하지 않습니다. Revit 리본 연결 업데이트와 Manager 업데이트 확인 버튼을 유지합니다.

AutoCAD 화면의 호환성/선택 오류와 비동기 화면 오류는 로컬 cad-panel-errors.log에 기록합니다. Navisworks는 빈 도구/리본 안내를 유지합니다. Manager의 미리보기 예시도 Native 도구로 바꾸어 제거된 pyRevit 제품을 찾다가 실패하지 않게 했습니다.

## Preview 55: 동봉 Revit 연결 패키지 수정

preview.54 이하의 일부 Manager 배포는 동봉 Host를 preview.8로 문서화했지만 실제 ZIP은 preview.1이었습니다. 로컬 SHA-256과 sidecar만 일치해도 빌드가 허용된 것이 원인입니다. preview.55는 GitHub 공식 host-v1.0.0-preview.8의 ZIP 해시 e4371baf…로 고정하고 실제 DLL 버전 preview.8을 확인했습니다. CAD stable1.0.1은 기존 공식 배포와 일치했습니다.

release-packages.lock.json이 동봉 버전·공식 tag·ZIP 해시를 기록하며, 빌드는 구형 Host ZIP과 그에 맞는 로컬 sidecar 조합도 거부합니다. 정식 Setup 빌드의 CAD도 고정하며 Portable 후보 빌드만 명시적 CAD 후보를 허용합니다. 현재 Host 교체는 Revit 종료 후 ‘Revit 연결 설치 / 업데이트’로 진행하고, 저장된 리본·도구 선택을 보존합니다. 업데이트가 실행 중 Revit을 강제 종료하지 않습니다.

## 프로그램 로더 관리

프로그램 로더 페이지에서 RoBIM CAD 로더(RoBIM-tech/RoBIM-CAD)와 RoBIM Revit Host 로더(RoBIM-tech/RoBIM-Revit-Addin)의 설치 경로와 동봉 DLL 일치 여부를 확인하고 적용할 수 있습니다. 로더 적용 전 해당 호스트를 종료해야 합니다. 관리되지 않거나 변경된 설치는 덮어쓰지 않으며 기존 설치와 선택은 보호합니다. CAD 선택 재준비 실패는 로더 설치와 별도로 표시합니다. Navisworks 로더는 준비 중입니다. 현재 적용 대상은 실행 중 Manager에 동봉된 검증 ZIP이며 GitHub 최신본을 자동 다운로드하지 않습니다. 실제 AutoCAD·Revit 적용 확인은 별도입니다.

## Manager preview.58 · CAD Loader 1.0.2-test.1

이 TEST 버전은 RoBIM-tech/RoBIM-CAD v1.0.2-test.1 ZIP과 SHA-256을 동봉합니다. 프로그램 로더 페이지는 동봉 파일을 적용합니다. AutoCAD 종료와 TEST 권한이 필요하며, 관리 기록과 실제 파일이 다르거나 외부 설치인 경우 덮어쓰지 않습니다. 설치 후 기존 선택 재준비가 실패하면 별도로 알립니다. CAD 실제 UI와 사용자 PC 업데이트·적용은 검증 전입니다.


CAD 리본 편집에서 Reload와 Manager 버튼의 위치·이름·묶음을 편집할 수 있습니다. Manager 자체 업데이트는 Revit/AutoCAD 실행과 독립적이지만 실행 중인 호스트의 고정 로더 교체는 종료 후 적용합니다. 이전 Manager의 업데이트 프로그램은 기존 종료 검사를 유지할 수 있습니다. 실제 호스트 적용은 별도 검증이 필요합니다.


프로그램 로더는 Manager 버전과 별도로 각 GitHub 저장소의 정식 또는 명시적으로 선택한 TEST 릴리스를 조회하고 SHA-256 검증 후 적용합니다. 로더 교체는 호스트 종료와 기존 설치 소유권 확인이 필요합니다. 테스트 채널은 권한이 필요합니다.


Manager 1.0.1 후보는 Manager 자체 업데이트에서 Revit/AutoCAD 종료를 요구하지 않습니다. 기존 버전에서 처음 전환할 때는 기존 검사에 따라 종료가 필요할 수 있습니다. 고정 로더 교체에는 해당 호스트 종료가 필요합니다.


다중 실행 TEST: 프로그램별 적용 상태에 실행 창별 완료·대기·실패 수와 PID를 표시한다. 디자인 토큰·배치 편집 계약은 유지한다. 실제 다중 GUI 검증 결과는 MULTI_SESSION_20261030.md와 전달 기록에서 구분한다.


Manager 1.1.1-test.2: 관리 버튼의 실제 이미지가 큰/작은/2단/3단 미리보기에 표시된다. 단독 Small 미리보기 크기도 선택을 반영한다. 기존 관리 버튼 ID·동작·사용자 저장 배치를 유지한다. MANAGEMENT_ICONS_AND_WORDING_20261030.md 참조.

Manager 1.1.4-test.2: 로그인 후 저장소별 권한 확인을 병렬 처리하고 확인된 도구부터 활성화합니다. Revit 재시작 후 적용 요청은 현재 실행 세션에 다시 준비합니다. docs/developer/SIGNIN_AND_SESSION_20261104.md 참조. 실제 PC 시간 측정·GUI 적용은 별도 검증입니다.

Manager 1.1.5-test.1: 권한 없는 미설치 카드 숨김, 설치 카드 제거 전용, 제거 적용 대기 표시. 기존 카드 스타일 사용. 실제 게스트 검증은 별도.

2026-11-04 Manager 1.1.5 정식 승격은 docs/developer/STABLE_115_20261104.md 참조. 권한 없는 도구의 제거 전용 표시를 포함하며 로더는 변경하지 않습니다.

2026-11-09: ‘현재 Revit에 다시 준비’는 새 세션별 적용 응답을 기다립니다. 도구 목록 스크롤은 배치 후 범위를 갱신하고 위치를 복원합니다. docs/developer/SESSION_RECOVERY_SCROLL_20261109.md 참조.

2026-11-11 Manager 1.1.6 정식: 현재 Revit 세션 다시 준비와 카드 스크롤 복원 개선을 포함합니다. docs/developer/STABLE_116_20261111.md 참조.


## 2.0.4 정식 · GitHub 로그인

GitHub 코드 창에 대기 시간을 표시하고 승인 직후 닫는다. 로그인 화면에서 계정 확인과 팀 확인을 구분한다. 실제 브라우저 최초 승인 검증은 별도다.

## 2.0.5-test.1 · 업데이트 검증 및 TEST 표시

계정 설정의 수동 조회는 TEST 설치를 별도 버튼으로 표시한다. 정식 설치에 새 TEST가 있으면 권한에 따라 업데이트 필터와 정렬에 포함하며 카드에 대상 버전을 표시한다. 일괄 설치 정책은 유지한다.
