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

`.github/workflows/release.yml`이 테스트를 통과한 코드를 플랫폼별로 NativeAOT 게시하고 배포 파일을 만듭니다.

| 플랫폼 | 런타임 식별자 | 배포 파일 |
|---|---|---|
| Windows x64 / ARM64 | `win-x64`, `win-arm64` | Inno Setup 설치 프로그램(`.exe`, `installer/NurseScheduler.iss`) |
| Linux x64 / ARM64 | `linux-x64`, `linux-arm64` | `.tar.gz` (`installer/package-linux.sh`) |
| macOS Apple Silicon / Intel | `osx-arm64`, `osx-x64` | `.app` 번들 zip (`installer/package-macos.sh`) |

배포 파일에는 CP-SAT만 담은 OR-Tools 네이티브 라이브러리(`google-ortools-native`)가 들어갑니다. CI의 `ortools-sat` job이 같은 버전(v9.15)의 OR-Tools를 RID별로 소스에서 빌드해(`native/ortools-sat/build.sh`, `build.ps1`) 캐시하고, 각 플랫폼에서 테스트를 통과한 뒤 `-p:OrToolsSatOnly=true`로 게시합니다. Google이 OR-Tools 네이티브 패키지를 배포하지 않는 Windows ARM64도 같은 방식으로 빌드합니다. 단, `osx-x64`는 교차 빌드를 지원하지 않아 공식 runtime 패키지를 그대로 씁니다. 배경과 측정 결과는 [docs/ortools-sat-only.md](docs/ortools-sat-only.md)를 참고하세요. `Google.OrTools` 패키지 버전을 올릴 때는 워크플로의 `ORTOOLS_TAG`와 `native/ortools-sat/`의 커밋 고정값도 함께 바꿔야 합니다.

PR에서는 배포 파일이 Actions 아티팩트로 올라갑니다. 릴리즈는 자동입니다. `NurseScheduler/NurseScheduler.csproj`의 `<Version>`을 올린 변경이 `master`에 합쳐지면 `v<버전>` 태그와 GitHub Release가 만들어지고 모든 배포 파일이 첨부됩니다. 버전을 올리지 않은 변경은 릴리즈를 만들지 않습니다.

`master` 보호 규칙, 자동 병합, Dependabot 처리 방식은 [docs/repository-settings.md](docs/repository-settings.md)에 정리되어 있습니다.

### 앱 자동 업데이트

배포용으로 게시한 앱(NativeAOT)은 시작할 때 GitHub Releases의 최신 릴리즈를 확인합니다. `dotnet run`으로 실행할 때는 확인하지 않습니다. 지금보다 높은 버전이 있으면 화면 위쪽에 알림이 뜹니다. "지금 업데이트"를 누르면 프로그램 종료를 한 번 더 확인한 뒤, 이 플랫폼용 배포 파일을 사용자 전용 임시 폴더에 내려받아 릴리즈에 기록된 SHA-256과 비교하고 설치한 다음 다시 실행합니다.

| 플랫폼 | 설치 방식 |
|---|---|
| Windows | 설치 프로그램을 `/SILENT /RELAUNCH=1`로 실행해 기존 설치를 덮어쓰고, 끝나면 앱을 다시 실행합니다. `/RELAUNCH=1` 없이 조용히 설치하면(관리자 배포 등) 앱을 실행하지 않습니다. |
| macOS | 앱을 종료한 뒤 `.app` 번들을 새 번들로 바꾸고 다시 엽니다. |
| Linux | 앱을 종료한 뒤 `.tar.gz`를 풀어 설치 폴더 내용을 바꾸고 다시 실행합니다. 백업은 임시 폴더에 두므로 설치 폴더에만 쓸 수 있으면 됩니다. |

해시가 없거나 다른 파일, 사전 배포(prerelease) 릴리즈는 설치하지 않습니다. 이 저장소의 GitHub 릴리즈 주소가 아닌 파일도 받지 않습니다. 설치 폴더에 쓸 권한이 없으면 자동 교체 대신 릴리즈 페이지에서 직접 내려받도록 안내합니다. macOS와 Linux에서 교체에 실패하면 이전 버전으로 되돌려 다시 실행하고, 다음 실행 때 실패 이유를 알림으로 보여 줍니다. 진행 기록은 앱 데이터 폴더(데이터베이스와 같은 곳)의 `update.log`에 남습니다. 배포 파일 이름 규칙을 바꾸면 `UpdateService.AssetNameFor`도 함께 고쳐야 합니다.

macOS 앱은 공증(notarization)을 받지 않아서 처음 열 때 Finder에서 우클릭 후 "열기"를 선택해야 합니다. Windows 설치 프로그램도 코드 서명이 없어서 SmartScreen 경고가 뜰 수 있습니다.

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
