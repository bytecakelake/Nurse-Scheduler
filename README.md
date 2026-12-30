# NurseScheduler

간호사 3교대 근무표를 자동으로 만들어 주는 데스크톱 프로그램입니다. 근무 규칙을 모두 지키면서 휴무가 공평하게 나뉘도록 근무표를 생성하고, 만들자마자 저장해 엑셀 내보내기까지 한 화면 흐름으로 처리합니다.

## 주요 기능

- **직원 관리**: 이름, 역할, 소속 팀, 최대 연속 근무일(1~4일, 기본 4일)을 등록·수정·삭제합니다.
- **희망 휴무 입력**: 대상 연월을 고르고 날짜를 눌러 직원별 희망 휴무(`W`)를 표시합니다.
- **근무표 자동 생성**: Google OR-Tools CP-SAT 솔버가 규칙을 만족하는 근무표를 만듭니다. 난수 시드를 바꾸면 서로 다른 배치가 나옵니다.
- **추가 밤 근무자 선택**: 리더가 맡는 밤 근무를 넘어서는 몫을 맡을 직원을 직접 지정합니다.
- **전월 이어받기**: 전월 저장 근무표의 마지막 며칠을 읽어 월 경계의 연속 근무와 밤 근무 규칙을 이어서 검사합니다.
- **자동 저장**: 만들거나 가져온 근무표는 확인 단계 없이 바로 저장되고, 앱을 다시 열어도 그 달의 근무표가 보입니다. 이미 저장된 달을 새로 만들거나 가져올 때는 먼저 묻고, 새 근무표가 생긴 뒤에만 기존 근무표를 지웁니다. 직원이나 희망 휴무가 바뀌어 저장된 근무표가 맞지 않으면 규칙 위반 경고로 알립니다.
- **불가능한 조건 진단**: 조건을 만족하는 근무표가 없을 때, 팀별 인원·추가 밤 근무자 부족 같은 원인이나 함께 지킬 수 없는 조건(직원 이름과 날짜 포함)을 알려 줍니다.
- **엑셀 가져오기·내보내기**: 월간 근무표를 엑셀 파일로 주고받습니다. 근무별 색상과 하단의 일별 인원 집계가 포함됩니다.
- **근무 색상 설정**: 설정의 `근무 색상`에서 근무 코드별 색을 바꾸면 근무표 화면과 엑셀 내보내기에 함께 적용됩니다. 코드별 또는 전체 초기화로 기본색으로 되돌립니다.
- **명령줄**: 앱과 같은 데이터로 터미널에서 근무표를 만들고 검사하고 내보내고 불러오는 `nurse-scheduler`가 함께 설치됩니다. [명령줄](#명령줄)을 보세요.
- **자동 업데이트**: 새 버전이 나오면 알림 막대로 알리고, 확인하면 내려받아 교체한 뒤 다시 시작합니다.

근무는 `D`(낮), `E`(저녁), `N`(밤), `M`(월·금 근무), `OFF`(휴무), `W`(희망 휴무)이고, 역할은 `Leader`, `General`, `Newbie`입니다. 근무표가 반드시 지키는 규칙은 [docs/requirements.md](docs/requirements.md)에 있습니다.

## 설치

[Releases](https://github.com/bytecakelake/Nurse-Scheduler/releases)에서 플랫폼에 맞는 파일을 받습니다.

| 플랫폼 | 설치 파일 | 설치 없이 실행 |
|---|---|---|
| Windows x64 / ARM64 | `…-win-x64-Setup.exe`, `…-win-arm64-Setup.exe` | `…-win-x64-Portable.zip`, `…-win-arm64-Portable.zip` |
| macOS Apple Silicon / Intel | `…-osx-arm64-Setup.pkg`, `…-osx-x64-Setup.pkg` | `…-osx-arm64-Portable.zip`, `…-osx-x64-Portable.zip` (`.app`) |
| Linux x64 / ARM64 | | `…-linux-x64.AppImage`, `…-linux-arm64.AppImage` (`chmod +x` 후 실행) |

안정판은 일반 릴리즈, 시험판은 Pre-release로 올라갑니다. 파일 이름에 `-beta`가 들어 있으면 시험판입니다.

내려받은 파일이 이 저장소의 릴리즈 워크플로로 빌드된 것인지 [GitHub CLI](https://cli.github.com/)로 확인할 수 있습니다. 이 확인은 증명이 붙은 릴리즈부터 됩니다.

```
gh auth login
gh attestation verify <내려받은 파일> --repo bytecakelake/Nurse-Scheduler --signer-workflow bytecakelake/Nurse-Scheduler/.github/workflows/release.yml
```

macOS 앱은 ad-hoc 서명만 했고 `.pkg`는 서명이 없으며, 둘 다 공증(notarization)을 받지 않았습니다. 처음 열 때 차단되면 "시스템 설정 > 개인정보 보호 및 보안"에서 "그래도 열기"를 누르세요(macOS 14 이하에서는 Finder에서 우클릭 후 "열기"도 됩니다). Windows 설치 파일도 코드 서명이 없어서 SmartScreen 경고가 뜰 수 있습니다.

### 업데이트

설치한 앱은 시작할 때 새 버전을 확인합니다. 새 버전이 있으면 화면 위에 알림 막대가 나오고, "지금 업데이트"를 누르면 종료를 확인한 뒤 내려받아 교체하고 다시 시작합니다. 확인이나 내려받기가 실패해도 앱은 그대로 쓸 수 있습니다. Portable도 같은 방식으로 업데이트되며, macOS Portable 앱은 "응용 프로그램" 폴더로 옮긴 뒤에 업데이트할 수 있습니다.

시험판으로 설치한 PC는 다음 시험판만 받고 안정판은 자동으로 받지 않습니다. 시험이 끝나면 안정판으로 다시 설치하세요. 데이터는 그대로 남습니다.

- Windows: 안정판 `Setup.exe`를 실행합니다. 이미 설치된 시험판을 덮어쓸지 묻습니다.
- macOS: `/Applications`(또는 `~/Applications`)의 `NurseScheduler.app`을 지운 뒤 안정판 `Setup.pkg`로 설치합니다.
- Linux: 시험판 `.AppImage`를 지우고 안정판 `.AppImage`를 씁니다.
- Portable: 시험판 폴더나 앱을 지우고 안정판 `Portable.zip`을 새로 풉니다.

### 데이터

직원 정보, 저장된 근무표, 바꾼 근무 색상은 데이터 폴더의 `roster.db`에 저장됩니다. 앱과 다른 폴더에 있어서 업데이트하거나 앱을 제거해도 남습니다. 엑셀 파일에는 월간 근무표만 담기고 직원 정보는 들어가지 않습니다.

| 플랫폼 | 데이터 폴더 | 앱 설치 위치 |
|---|---|---|
| Windows | `%APPDATA%\NurseScheduler` | `%LOCALAPPDATA%\NurseScheduler` |
| macOS | `~/Library/Application Support/NurseScheduler` | `/Applications/NurseScheduler.app`(또는 `~/Applications`) |
| Linux | `~/.local/share/NurseScheduler`(`$XDG_DATA_HOME`이 있으면 `$XDG_DATA_HOME/NurseScheduler`) | 내려받은 `.AppImage` 파일 자체 |

### 명령줄

앱과 같은 폴더에 콘솔 실행 파일 `nurse-scheduler`가 함께 설치됩니다(앱은 화면 프로그램이라 터미널에 출력할 수 없어 따로 있습니다). 같은 데이터 폴더와 같은 데이터를 쓰므로 앱이 열려 있어도 됩니다. 직원, 희망 휴무, 설정은 앱에서 고칩니다.

| 플랫폼 | 실행 파일 위치 |
|---|---|
| Windows | `%LOCALAPPDATA%\NurseScheduler\current\nurse-scheduler.exe` (Portable zip은 압축을 푼 폴더) |
| macOS | `/Applications/NurseScheduler.app/Contents/MacOS/nurse-scheduler` |
| Linux | AppImage를 `./NurseScheduler….AppImage --appimage-extract`로 풀면 `squashfs-root/usr/bin/nurse-scheduler` (풀어 낸 사본은 Velopack이 업데이트하지 않으므로 앱을 업데이트한 뒤에는 새 AppImage에서 다시 풀어야 합니다) |

자주 쓰려면 그 폴더를 `PATH`에 더하거나 별칭을 만드세요. 예(Windows PowerShell): `& "$env:LOCALAPPDATA\NurseScheduler\current\nurse-scheduler.exe" generate 2027-01`

```text
nurse-scheduler generate 2027-01      근무표를 만들어 바로 저장합니다
nurse-scheduler check 2027-01         저장된 근무표가 규칙을 지키는지 검사합니다
nurse-scheduler export 2027-01        현재 폴더에 근무표_2027-01.xlsx로 내보냅니다
nurse-scheduler import 2027-01 파일.xlsx   엑셀 파일을 그 달의 근무표로 저장합니다
nurse-scheduler staff                 직원 목록을 봅니다
nurse-scheduler help [명령]           도움말을 봅니다
```

- 만든 근무표와 불러온 근무표는 앱처럼 묻지 않고 바로 저장됩니다. 이미 저장된 달을 바꿀 때와 이미 있는 파일을 덮어쓸 때만 먼저 묻습니다. 터미널이 아닌 입력(파이프, 파일)에서는 묻지 않고 하지 않으며, 묻지 않고 바꾸려면 `--replace`를 붙입니다.
- `generate`의 공정성 단계와 시드는 앱의 만들기 설정을 따르고, `--fairness fast|normal|thorough`, `--seed 정수`로 이번 한 번만 바꿉니다. 근무 규칙은 앱과 같으며 어떤 옵션으로도 완화되지 않습니다.
- 계산 중 `Ctrl+C`를 한 번 누르면 멈춥니다. 규칙을 지키는 근무표를 이미 찾았으면 저장할지 묻고, 아니면 아무것도 바뀌지 않습니다.
- 종료 코드는 0 성공, 1 실패, 2 사용법 오류, 3 하지 않음(아니오, 취소)입니다. 자세한 규칙은 [docs/requirements.md](docs/requirements.md#명령줄)에 있습니다.

### 1.1.0-beta.2까지의 버전에서 옮기기

> [!WARNING]
> 새 버전은 1.1.0-beta.2까지의 직원 정보와 근무표를 이어받지 않습니다. 새로 설치하거나 앱의 업데이트 알림을 누르기 **전에** 필요한 달의 근무표를 엑셀로 내보내세요.

1. 이전 버전에서 필요한 달의 근무표를 엑셀로 내보내고, 직원의 이름, 팀, 역할을 적어 둡니다.
2. 이전 버전을 제거합니다. Windows는 "설정 > 앱 > 설치된 앱"(Windows 10은 "앱 및 기능")에서 제거하고, macOS는 `NurseScheduler.app`을, Linux는 압축을 풀었던 폴더나 `.AppImage`를 지웁니다.
3. 새 버전을 설치합니다. Windows에서 "이미 설치되어 있습니다"라는 창이 뜨면 이전 데이터 폴더가 남아 있는 것입니다. **[복구]를 누르면 이전 데이터가 지워지고**, 취소하면 설치하지 않습니다. 이전 데이터를 보관하려면 취소하고 `%LOCALAPPDATA%\NurseScheduler` 폴더의 이름을 바꾼 뒤 다시 설치합니다. 명령줄에서 `--silent`로 설치하면 묻지 않고 지웁니다.
4. 직원을 이전과 같은 이름으로 등록합니다.
5. 내보낸 엑셀 파일에서 `ID` 열을 지운 뒤 불러옵니다. 직원 번호가 새로 정해지므로, 이름으로만 맞춰야 합니다.

macOS와 Linux에서는 이전 데이터가 데이터 폴더의 `nurse_scheduler.db`에 남아 있지만 새 버전은 사용하지 않습니다.

## 개발

C# / .NET 10, [Avalonia UI](https://avaloniaui.net/), [Material.Avalonia](https://github.com/AvaloniaCommunity/Material.Avalonia), [Google OR-Tools](https://developers.google.com/optimization) CP-SAT, SQLite.Framework, [MiniExcel](https://github.com/mini-software/MiniExcel), [Velopack](https://github.com/velopack/velopack)을 쓰며 NativeAOT로 게시합니다. 빌드 방법은 [docs/development.md](docs/development.md)를 참고하세요.

| 문서 | 내용 |
|---|---|
| [docs/requirements.md](docs/requirements.md) | 도메인 규칙: 근무, 역할, 하드 제약, 엑셀 형식 |
| [docs/development.md](docs/development.md) | 빌드, 구조, 작업 원칙, 검증, OR-Tools native, 기여 방법 |
| [docs/releasing.md](docs/releasing.md) | 버전 규칙, 안정판·시험판, 릴리즈 절차 |

보안 문제는 [SECURITY.md](SECURITY.md)의 방법으로 알려 주세요.

## 라이선스

Apache License 2.0 — [LICENSE](LICENSE)를 참고하세요. 번들된 서드파티 구성요소의 라이선스는 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)에 정리되어 있습니다.
