# NurseScheduler

간호사 3교대 근무표를 자동으로 만들어 주는 데스크톱 프로그램입니다. 근무 규칙을 모두 지키면서 휴무가 공평하게 나뉘도록 근무표 후보를 생성하고, 확인한 뒤 확정·저장·엑셀 내보내기까지 한 화면 흐름으로 처리합니다.

## 주요 기능

- **직원 관리**: 이름, 역할, 소속 팀, 최대 연속 근무일(기본 4일)을 등록·수정·삭제합니다.
- **희망 휴무 입력**: 대상 연월을 고르고 날짜를 눌러 직원별 희망 휴무(`W`)를 표시합니다.
- **근무표 자동 생성**: Google OR-Tools CP-SAT 솔버가 규칙을 만족하는 근무표 후보를 만듭니다. 난수 시드를 바꾸면 서로 다른 배치가 나옵니다.
- **추가 밤 근무자 선택**: 리더가 맡는 밤 근무를 넘어서는 몫을 맡을 직원을 직접 지정합니다.
- **전월 이어받기**: 전월 확정 근무표의 마지막 며칠을 읽어 월 경계의 연속 근무와 밤 근무 규칙을 이어서 검사합니다.
- **확정과 수정**: 마음에 드는 후보를 확정해 저장하고, 이후 직접 고치면 규칙 위반 경고가 바로 표시됩니다.
- **불가능한 조건 진단**: 조건을 만족하는 근무표가 없을 때 병목이 되는 날짜와 충돌하는 규칙을 알려 줍니다.
- **엑셀 가져오기·내보내기**: 월간 근무표를 엑셀 파일로 주고받습니다. 근무별 색상과 하단의 일별 인원 집계가 포함됩니다.
- **자동 업데이트**: 새 버전이 나오면 알림 막대로 알리고, 확인하면 내려받아 교체한 뒤 다시 시작합니다.

## 근무 규칙

| 근무 | 의미 |
|---|---|
| `D` | 낮 |
| `E` | 저녁 |
| `N` | 밤 |
| `M` | 월요일과 금요일에만 배정되는 근무 |
| `OFF` / `W` | 휴무 / 희망 휴무 |

역할은 `Leader`, `General`, `Newbie` 세 가지이며 `Leader`는 `E` 근무를 하지 않습니다. 생성된 근무표는 다음 규칙을 반드시 지킵니다.

- 매일 `D`, `E`, `N` 근무에 1팀과 2팀 각각 1명을 배정합니다. `M`은 월요일과 금요일에만 1명을 배정합니다.
- 희망 휴무는 반드시 반영하며, 희망 휴무 전날에는 밤 근무를 배정하지 않습니다.
- 한 달 휴무 일수(`OFF`와 `W` 합계)를 전 직원에게 고르게 나눕니다.
- 연속 근무는 최대 4일이고 그 뒤에는 휴무입니다.
- 밤 근무는 연속 3회를 넘지 못하며, 밤 근무가 끝나면 이틀을 연속으로 쉽니다.
- `E` 다음 날 `D` 근무는 금지됩니다.
- 1팀 신규 직원과 2팀 신규 직원은 같은 날 같은 근무를 하지 않습니다.
- 리더는 한 달에 밤 근무를 정확히 4회(연속 2회씩 2번) 맡습니다.

## 기술 스택

- C# / .NET 10, [Avalonia UI](https://avaloniaui.net/) 12, CommunityToolkit.Mvvm
- [Google OR-Tools](https://developers.google.com/optimization) CP-SAT 솔버
- [MiniExcel](https://github.com/mini-software/MiniExcel): 월간 근무표 입출력 전용
- SQLite.Framework: 직원 정보와 확정된 근무표를 로컬 데이터베이스에 저장
- NativeAOT 게시를 지원하도록 구성
- 글꼴: [Pretendard](https://github.com/orioncactus/pretendard)

직원 정보와 확정된 근무표는 사용자 데이터 폴더의 `NurseScheduler/nurse_scheduler.db`에 저장됩니다. 엑셀 파일은 월간 근무표를 주고받는 용도로만 쓰입니다.

## 빌드와 실행

.NET SDK 10.0.405 이상(10.0.x)이 필요합니다(`global.json` 참고). 최소 버전은 Dependabot이 보안 패치에 맞춰 올립니다.

```sh
dotnet run --project NurseScheduler/NurseScheduler.csproj
dotnet test NurseScheduler.slnx
```

NativeAOT로 게시하려면 대상 플랫폼의 런타임 식별자를 지정합니다.

```sh
dotnet publish NurseScheduler/NurseScheduler.csproj -c Release -r win-x64
```

## 설치 프로그램 배포

`.github/workflows/release.yml`이 테스트를 통과한 코드를 플랫폼별로 NativeAOT 게시하고, [Velopack](https://github.com/velopack/velopack)(`vpk pack`)으로 설치 파일과 업데이트 패키지를 만듭니다.

| 플랫폼 | 런타임 식별자(안정판 채널) | 설치 파일 | 설치 없이 실행(Portable) |
|---|---|---|---|
| Windows x64 / ARM64 | `win-x64`, `win-arm64` | `…-Setup.exe` | `…-Portable.zip` |
| Linux x64 / ARM64 | `linux-x64`, `linux-arm64` | `….AppImage`(설치 없이 실행) | |
| macOS Apple Silicon / Intel | `osx-arm64`, `osx-x64` | `…-Setup.pkg` | `…-Portable.zip`(`.app` 번들) |

배포 파일에는 CP-SAT만 담은 OR-Tools 네이티브 라이브러리(`google-ortools-native`)가 들어갑니다. CI의 `ortools-sat` job이 같은 버전(v9.15)의 OR-Tools를 RID별로 소스에서 빌드해(`native/ortools-sat/build.sh`, `build.ps1`) 캐시하고, 각 플랫폼에서 테스트를 통과한 뒤 `-p:OrToolsSatOnly=true`로 게시합니다. Google이 OR-Tools 네이티브 패키지를 배포하지 않는 Windows ARM64도 같은 방식으로 빌드합니다. 단, `osx-x64`는 교차 빌드를 지원하지 않아 공식 runtime 패키지를 그대로 씁니다. 배경과 측정 결과는 [docs/ortools-sat-only.md](docs/ortools-sat-only.md)를 참고하세요. `Google.OrTools` 패키지 버전을 올릴 때는 워크플로의 `ORTOOLS_TAG`와 `native/ortools-sat/`의 커밋 고정값도 함께 바꿔야 합니다.

PR에서는 배포 파일이 RID별 Actions 아티팩트(`velopack-<rid>`)로 올라갑니다. 릴리즈는 자동입니다. `NurseScheduler/NurseScheduler.csproj`의 `<Version>`을 올린 변경이 `master`에 합쳐지면 `v<버전>` 초안 릴리즈를 만들고, 채널마다 `vpk upload github`으로 파일과 업데이트 목록(`releases.<채널>.json`)을 올린 뒤 공개합니다. 버전을 올리지 않은 변경은 릴리즈를 만들지 않습니다. 릴리즈 빌드는 패키징할 때 직전 릴리즈의 full 패키지를 내려받아, 바뀐 부분만 담은 차분(delta) 패키지도 함께 만듭니다.

### 안정판과 시험판

업데이트 채널은 브랜치가 아니라 `<Version>`으로 나눕니다. 브랜치는 `master` 하나입니다.

| | 안정판 | 시험판 |
|---|---|---|
| `<Version>` 예 | `1.1.0` | `1.1.0-beta.1`(꼬리표가 있으면 시험판) |
| 채널 | `<rid>`(예: `win-x64`) | `<rid>-beta`(예: `win-x64-beta`) |
| GitHub 릴리즈 | 일반 릴리즈(Latest) | Pre-release |

앱은 설치할 때 쓴 설치 파일의 채널을 기억하고 같은 채널에서만 업데이트를 받습니다. 그래서 시험판 설치 파일로 설치한 PC는 다음 시험판만 받고, 안정판 PC는 시험판을 받지 않습니다. 시험판 PC는 안정판(`1.1.0`)과 안정판 핫픽스도 자동으로 받지 않으므로, 시험이 끝나면 안정판으로 다시 설치합니다. 데이터는 그대로 남습니다.

- Windows: 안정판 `Setup.exe`를 실행합니다. 이미 설치된 시험판을 덮어쓸지 묻습니다.
- macOS: `/Applications`(또는 `~/Applications`)의 `NurseScheduler.app`을 지운 뒤 안정판 `Setup.pkg`로 설치합니다.
- Linux: 시험판 `.AppImage`를 지우고 안정판 `.AppImage`를 씁니다.
- Portable: 시험판 폴더나 앱을 지우고 안정판 `Portable.zip`을 새로 풉니다.

새 기능은 시험판(`1.1.0-beta.1`, `beta.2`, …)으로 먼저 내서 시험 PC에서 설치와 업데이트를 확인합니다. 확인이 끝나면 같은 코드에서 꼬리표만 뗀 버전(`1.1.0`)으로 안정판을 냅니다. 앱은 최근 GitHub 릴리즈 10개만 보고 업데이트를 찾으므로, 안정판 사이의 시험판은 9개 이하로 유지합니다. 넘으면 업데이트가 늦은 안정판 PC가 최신 안정판을 찾지 못합니다.

`master`에 아직 시험 중인 변경이 있는데 안정판에 급한 수정이 필요하면, 그때만 안정판 태그(예: `v1.1.0`)에서 `hotfix/1.1.1` 같은 브랜치를 만들어 고칩니다. 지금 릴리즈는 `master` 푸시에서만 만들어지므로, 이런 일이 생기면 그 브랜치에서도 릴리즈하도록 워크플로를 고칩니다.

### 자동 업데이트

설치 파일로 설치한 앱은 시작할 때 GitHub Releases에서 같은 채널의 새 버전을 확인합니다. 새 버전이 있으면 화면 위에 알림 막대가 나오고, "지금 업데이트"를 누르면 종료를 확인한 뒤 내려받아 교체하고 다시 시작합니다. 확인이나 내려받기가 실패해도 앱은 그대로 쓸 수 있습니다. Portable 파일도 같은 방식으로 업데이트됩니다. 단, macOS Portable 앱은 "응용 프로그램" 폴더로 옮긴 뒤에 업데이트할 수 있습니다. `dotnet run`처럼 Velopack으로 패키징하지 않은 실행에서는 확인하지 않습니다.

직원과 근무표 데이터는 앱과 다른 폴더에 있어서 업데이트하거나 앱을 제거해도 남습니다.

| 플랫폼 | 데이터 폴더 | 앱 설치 위치 |
|---|---|---|
| Windows | `%LOCALAPPDATA%\NurseScheduler` | `%LOCALAPPDATA%\bytecakelake.NurseScheduler` |
| macOS | `~/Library/Application Support/NurseScheduler` | `/Applications/NurseScheduler.app`(또는 `~/Applications`) |
| Linux | `~/.local/share/NurseScheduler`(`$XDG_DATA_HOME`이 있으면 `$XDG_DATA_HOME/NurseScheduler`) | 내려받은 `.AppImage` 파일 자체 |

v1.0.0은 Inno Setup 설치 프로그램과 압축 파일로 배포했기 때문에 자동 업데이트를 받지 못합니다. 새 버전을 한 번 직접 설치하세요. 데이터는 그대로 이어집니다.

- Windows: 새 `Setup.exe`로 설치한 뒤, 이전 버전은 "설정 > 앱 > 설치된 앱"(Windows 10은 "앱 및 기능")에서 제거합니다.
- macOS: 이전 `NurseScheduler.app`을 지우고 새 `Setup.pkg`로 설치합니다.
- Linux: 압축을 풀었던 이전 폴더를 지우고 새 `.AppImage`에 실행 권한을 준 뒤(`chmod +x`) 실행합니다.

`master` 보호 규칙, 자동 병합, Dependabot 처리 방식은 [docs/repository-settings.md](docs/repository-settings.md)에 정리되어 있습니다.

macOS 앱은 ad-hoc 서명만 했고 `.pkg` 설치 파일은 서명이 없으며, 둘 다 공증(notarization)을 받지 않았습니다. 처음 열 때 차단되면 "시스템 설정 > 개인정보 보호 및 보안"에서 "그래도 열기"를 누르세요(macOS 14 이하에서는 Finder에서 우클릭 후 "열기"도 됩니다). Windows 설치 파일도 코드 서명이 없어서 SmartScreen 경고가 뜰 수 있습니다.

## 프로젝트 구조

```text
NurseScheduler/
  Models/                  도메인 모델
  Services/
    DatabaseService.cs     SQLite 저장소
    Excel/                 월간 근무표 엑셀 입출력
    Scheduler/             CP-SAT 엔진, 규칙 검증, 불가능 조건 진단
  ViewModels/              직원 관리, 희망 휴무, 근무표 화면 로직
  Views/                   Avalonia 화면
NurseScheduler.Tests/      xUnit 테스트 (스케줄러, 엑셀, 데이터베이스, 뷰모델)
```

## 라이선스

Apache License 2.0 — [LICENSE](LICENSE)를 참고하세요. 번들된 서드파티 구성요소의 라이선스는 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)에 정리되어 있습니다.
