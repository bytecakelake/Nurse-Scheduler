# 개발 안내

코드를 고치거나 리뷰할 때 따르는 구조와 절차입니다. 도메인 규칙은 [requirements.md](requirements.md)를 따릅니다.

## 빌드와 테스트

.NET SDK 10.0.405 이상(10.0.x)이 필요합니다(`global.json`).

```sh
dotnet build NurseScheduler.slnx -c Release
dotnet test NurseScheduler.slnx -c Release
dotnet publish NurseScheduler/NurseScheduler.csproj -c Release -r <RID>   # NativeAOT
dotnet publish NurseScheduler.Cli/NurseScheduler.Cli.csproj -c Release -r <RID>   # 명령줄(NativeAOT)
```

## 구조

```text
NurseScheduler/
  Models/                  도메인 모델
  Services/
    DatabaseService.cs     SQLite 저장소(직원, 팀, 근무표, 색, 설정). 표 만들기와 기본 팀 채우기는 한 트랜잭션
    Errors/                오류 객체(AppError)와 기능별 오류 코드
    Logging/               일정량만 보관하는 진단 로그
    Excel/                 월간 근무표 엑셀 입출력
    Scheduler/             CP-SAT 엔진, 규칙 검증, 불가능 조건 진단
    Update/                Velopack 자동 업데이트(Velopack으로 패키징하지 않은 `dotnet run` 실행에서는 확인하지 않음)
  ViewModels/              화면 로직
    Errors/                오류 코드를 화면 문구로 바꾸는 기능별 파일
  Views/                   Avalonia 화면
    Pages/                 쪽별 UserControl(근무표, 희망 휴무, 직원, 설정)
NurseScheduler.Cli/        명령줄 실행 파일(nurse-scheduler). 앱의 Models, Services 소스를 링크하며 Avalonia를 쓰지 않음
NurseScheduler.Tests/      xUnit 테스트(앱)
NurseScheduler.Cli.Tests/  xUnit 테스트(명령줄). 앱 프로젝트와 같은 소스가 둘이 되어 모호하므로 앱 프로젝트를 참조하지 않음
native/ortools-sat/        CP-SAT 전용 OR-Tools native 빌드 스크립트
```

계층 경계는 다음과 같습니다.

- 스케줄링 규칙은 Avalonia 화면과 저장 코드에 두지 않습니다. 화면은 상태와 명령만 보여 주고 솔버·저장 규칙을 다시 구현하지 않습니다.
- 솔버는 직원, 희망 휴무, 전월 이월, 추가 밤 근무자, 시드를 명시적인 입력으로 받습니다.
- 만든 근무표는 규칙 검사기를 통과한 것만 저장하고, 새 근무표가 생기기 전에는 저장된 근무표를 지우지 않습니다. 솔버의 중간 결과는 화면에만 보이고 저장하지 않습니다. 근무표 교체는 한 트랜잭션으로 처리합니다.
- 퇴사는 직원의 `LastWorkMonth`(연 × 100 + 월, 비어 있으면 재직)로 표현하고, 누가 어느 달에 일하는지는 `Models/StaffRoster`만 정합니다. 직원 목록을 쓰는 새 코드는 `GetAllStaff()`를 그대로 쓰지 않고 `StaffRoster.WorkingIn`(`ScheduleRequest.WorkingStaff`, `DatabaseService.GetStaffWorkingIn`)이나 저장된 줄이 있는 직원까지 담는 `InRoster`를 거칩니다. 엔진의 미리 보는 날은 다음 달에 일하지 않는 직원을 쉬는 것으로 둡니다. 재직 중인 직원의 삭제는 `DatabaseService.DeleteStaff`가 막습니다. 직원 화면도 묻기 전에 같은 오류를 보여 주지만, 규칙은 저장 쪽에서 지킵니다. 마지막 근무 달은 `RetireStaff`와 `ReinstateStaff`만 바꾸며, `AddStaff`와 `UpdateStaff`는 건드리지 않습니다.
- 근속 월수(`StaffMemberEntity.TenureMonths`, 비어 있으면 입력하지 않음)는 직접 입력하는 값이며 `DatabaseService.AddStaff`와 `UpdateStaff`가 음수와 1200 초과를 거절합니다(`StaffErrors.TenureInvalid`). 열은 기본값이 비어 있는 추가 열이라 `AddMissingStaffColumns`가 이전 파일에 더하며, 이전 파일을 여는 시험이 있습니다. 근무표 지문은 `RosterFingerprint.Compute`(`v2:` 접두사, 같은 팀 안의 근속 순위 포함. 근속 월수 값은 넣지 않아 달마다 모두 +1 해도 지문이 그대로)이고 접두사가 없는 이전 지문은 `Matches`가 근속을 뺀 옛 식으로 견주므로, 업그레이드만으로 저장된 달이 `직원 정보가 바뀜`이 되지 않습니다. 입력이 바뀌었는지 비교(`InputSnapshot`, `RosterViewModel.IsSameStaff`)는 근속 월수도 봅니다.
- 직원은 팀을 번호(`StaffMemberEntity.TeamId`)로 가리킵니다. 팀 표(`TeamEntity`)는 `DatabaseService`가 처음 열 때 1팀과 2팀으로 채웁니다. 열기는 `BEGIN IMMEDIATE`로 쓰기 잠금을 먼저 잡고 제한 시간까지 기다립니다. 읽다가 쓰기로 올리는 방식은 기다리지 않고 바로 `database is locked`로 실패하므로 바꾸지 않습니다. 팀의 순서는 번호(만든 순서)이고, 팀 번호만으로 입력이 같은지 비교합니다. 이름은 결과와 무관하므로 계산하는 동안 이름만 바뀌어도 결과를 씁니다. 다만 근무표를 만들지 못했을 때는 이유에 계산을 시작할 때의 이름이 들어 있어, 이름이 바뀌었으면 이유를 보이지 않고 팀이 바뀐 것으로 알립니다. 지운 팀의 이름을 새 팀이 다시 쓸 수 있으므로 팀을 이름으로 맞추는 코드는 두지 않습니다(`TeamEntity.Name`에는 유일 색인이 없고, 지우지 않은 팀 사이의 중복은 `DatabaseService`가 막습니다). 퇴사한 직원이 속한 팀을 지우면 기록을 남기고 `TeamEntity.IsDeleted`만 켭니다(`DeleteTeam`). 어느 팀이 그 달에 있는지는 `StaffRoster.TeamsIn` 한 곳이 정하며, 지우지 않은 팀과 그 팀 직원이 그 달에 일하는 지운 팀입니다. 팀 목록을 쓰는 새 코드는 `GetTeams()`나 `ScheduleRequest.Teams`를 그대로 세지 않고 `ScheduleRequest.MonthTeams`나 `TeamRoster.Resolve(팀, 직원, 연, 월)`을 거칩니다. 직원 화면의 팀 선택은 지우지 않은 팀만 보입니다(퇴사한 직원은 화면에서 고치지 않지만, 저장소는 지운 팀에 속한 퇴사한 직원을 그 팀에 둔 채 고치는 것을 허용합니다). 삭제 질문은 `IsKeptWhenDeleted`로 기록이 남는지 알 수 있습니다. 재직으로 되돌리면(`ReinstateStaff`) 지운 팀도 되살리고, 이름을 다른 팀이 쓰고 있으면 거절합니다. 지운 팀의 마지막 직원을 삭제하거나 옮기면 표시만 남은 기록도 같은 트랜잭션에서 지웁니다. 사람이 읽는 글과 격자의 팀 이름은 `TeamRoster.Label`(직원의 `TeamLabel`, 근무표·희망 휴무 줄의 `TeamLabel`)을 거치고, 격자는 팀 이름이 아니라 `GridRowLabel.TeamId`로 줄을 묶습니다. 근무표 격자의 일별 인원 기준은 보이는 달의 팀 수(`RosterViewModel.ShownTeamCount`)입니다. 팀 이름은 사용자 글자라 로그에 남기지 않고, 엑셀에는 수식이 아닌 문자열 칸으로 씁니다.
- `DatabaseService`에서 읽은 뒤 쓰는 트랜잭션은 `BeginTransaction` 직후 다른 문장보다 먼저 `AcquireWriteLock`을 호출합니다. SQLite.Framework의 트랜잭션은 SAVEPOINT이므로 읽은 뒤 쓰기 잠금으로 올리면 사용 중 제한 시간을 기다리지 못합니다.
- 데이터 폴더는 `AppFolders.Data` 한 곳에서 정합니다. Windows에서는 설치 도구가 `%LOCALAPPDATA%\NurseScheduler`를 설치 폴더로 쓰고 통째로 지우므로, 데이터를 그 안에 두지 않습니다.
- 화면을 바꿀 때는 로딩, 솔버 진행, 불가능·오류, 저장됨, 검증 경고 상태를 모두 보여 줍니다.
- 아이콘은 Material.Icons.Avalonia에 있으면 그것을 쓰고, 글꼴은 번들된 Pretendard만 씁니다. Material 테마의 기본 글꼴 자원(`MaterialDesignFonts`)은 `App.axaml`에서 Pretendard로 덮어씁니다.
- 화면의 색과 모양은 `Styles/Tokens.axaml`의 토큰, `Styles/Controls.axaml`의 컨트롤 템플릿, `Styles/AppStyles.axaml`의 스타일 클래스로만 정합니다. XAML에 색 값을 직접 쓰지 않고, 값에 따라 달라지는 모양은 뷰모델의 bool 속성을 스타일 클래스에 묶어 고릅니다. 사용자가 바꿀 수 있는 근무 코드 배경색은 예외로, `Models/ShiftPalette.cs`가 기본값과 글자색 판단을 갖고 `Views/ShiftBrushes.cs`가 앱 자원으로 채웁니다. 화면과 엑셀은 같은 팔레트와 같은 글자색 판단을 쓰며, 기본색을 화면용과 엑셀용으로 나누지 않습니다.
- 앱 설정(`Models/AppSettings.cs`)은 `AppSettingEntity`에 이름과 글자 값 한 줄씩 저장합니다. 열을 설정마다 두지 않으므로 설정을 더해도 표를 바꾸지 않아 이전 설정 위에 새 설정을 더하는 데 이전 파일 변환이 필요 없고, 알 수 없는 이름은 읽지도 지우지도 않습니다. 바꾸지 않은 설정은 행이 없고, 기본값으로 되돌리면 행을 지웁니다. 읽을 때는 설정마다 따로 해석해 읽을 수 없거나 범위를 벗어난 값만 기본값으로 읽고, 읽다가 저장된 값을 고치지 않습니다. 만들기 설정의 범위는 `CpSatSolverSettings.Validate`가 정하며 설정 쪽에 같은 검사를 다시 쓰지 않습니다. 현재 값은 `SettingsViewModel.Current` 하나이며 `MainViewModel`이 만든 같은 객체를 설정 화면과 `RosterViewModel`이 나눠 씁니다. 만들기는 시작할 때마다 `Current`를 읽고(계산 중에 바뀐 값은 다음 만들기에 적용), 만들 때 이번에만 고른 공정성 수준(`RosterViewModel.OneTimeFairness`)은 그 만들기가 시작하면 비워 저장된 기본값을 바꾸지 않습니다. 표 밀도는 `Current`의 변경 알림으로 화면이 따라갑니다. 만들기 설정은 한 트랜잭션으로 함께 되돌립니다(`ResetGeneration`). 설정을 더할 때는 `AppSettings`에 이름과 읽기·쓰기를 더하고 `AppSettingsTests`에 읽을 수 없는 값의 시험을 더합니다. 휴무 기준 완화의 세 설정(`relax-mode`, `relax-first`, `relax-off-limit`)도 같은 행 하나씩이며 `GenerationNames`에 들어 있어 `기본값으로`가 함께 되돌립니다. 완화는 `RelaxationKind`에 값을 더하고 `RelaxationOrder.Default`와 `RelaxationPlanner`에 단계를 더하면 되고, 설정 이름과 저장 형식(`SavedRosterInfoEntity.Relaxations`의 `;`로 이은 항목)은 바뀌지 않습니다. 세 번째 완화(연속 근무일 늘리기, #48)는 휴무 합계가 모자라지 않은 달에도 쓰므로 `RelaxationPlanner.FeasibleStages`가 휴무 줄이기와 `M` 없애기는 휴무가 모자란 달에만, 연속 근무일 늘리기는 어느 달에나 단계에 넣습니다. 설정 이름과 시도 순서 설정(`relax-first`는 `mid`, `run`을 더 읽음)은 그대로이고, 저장 형식은 `run=직원번호:일수` 항목만 더했습니다. 한도 30일은 `RelaxationOptions.RelaxedConsecutiveDays` 한 곳입니다.
- 설정 화면은 `SettingsPageViewModel`이 항목(화면, 생성, 프로그램 정보)을 나누어 `GenerationSettingsViewModel`, `AboutViewModel`, `ShiftColorsViewModel`을 맡고, 고르는 칸은 저장된 `Current`에서 읽으므로 저장하지 못하면 지금 쓰는 값으로 돌아옵니다. 숫자 입력칸은 `SettingEntryViewModel`이 같은 방식으로 다룹니다. 근무 색상 미리보기(`Views/ShiftPreview.cs`)는 `RosterGridLayout`과 같은 크기 규칙으로 그립니다. 폴더 열기는 `IFolderOpener`로 나누어 시험에서 가짜로 바꿉니다. 직접 하는 업데이트 확인은 이미 시작한 업데이트(`IsBusy`, `IsConfirming`)의 질문과 메시지를 덮어쓰지 않습니다. `MainWindow`는 페이지의 방향키와 Home, End를 처리된 것으로 두어 `Carousel`이 화면을 바꾸지 못하게 합니다.
- 명령줄(`NurseScheduler.Cli`, 어셈블리 이름 `nurse-scheduler`)은 앱과 같은 `Models/`, `Services/`(업데이트와 폴더·파일 열기 제외), `ViewModels/Errors/` 소스를 링크(`<Compile Include=…>`)로 자기 어셈블리에 컴파일합니다. 앱 프로젝트를 참조하지 않는 것이 핵심입니다. 참조하면 NativeAOT가 앱의 화면 코드(Avalonia)까지 컴파일해 실행 파일이 약 60MB(링크는 약 16MB)가 되고 화면 쪽 트리밍 경고가 따라옵니다. 그래서 `Models/`와 `Services/`에는 Avalonia, CommunityToolkit.Mvvm, Velopack을 쓰는 코드를 두지 않습니다(어기면 명령줄 빌드가 깨지고 `CliPackageTests`가 알립니다). 이 폴더에 파일을 더하면 명령줄에도 자동으로 들어가므로 파일 목록을 따로 고치지 않습니다. 패키지는 앱과 같은 버전을 직접 적습니다(`CliPackageTests`가 맞는지 확인하며 Dependabot이 한쪽만 올리면 알려 줍니다). `<Version>`은 `NurseScheduler.csproj`의 값을 읽습니다. 화면 코드가 대화상자로 하던 생성하기, 불러오기, 내보내기는 `RosterViewModel`에 있으므로 명령줄은 같은 순서를 `GenerateCommand`, `ImportCommand`, `ExportCommand`에 다시 씁니다. 순서를 바꾸는 변경은 두 곳을 함께 고칩니다: 입력이 바뀌지 않았는지(`InputSnapshot`은 화면과 달리 근무표를 찾지 못해도 이월을 비교합니다), 저장(`DatabaseService.TryReplaceSavedSchedule`의 확인값과 검사 콜백), 이미 저장된 달 확인. 규칙은 두지 않고 서비스만 부릅니다.
- 명령줄이 사람과 주고받는 것은 `Terminal` 하나입니다. 결과는 표준 출력, 오류·안내·진행·질문은 표준 오류로 보내 출력을 파일로 돌려도 질문이 가려지지 않습니다. 질문은 입력이 터미널일 때만 하고 아니면 하지 않은 것으로 봅니다(`--replace`가 없으면 덮어쓰지 않습니다). 시험(`NurseScheduler.Cli.Tests`)은 가짜 터미널(`FakeTerminal`)과 임시 데이터베이스로 명령마다 새 연결을 열고, 솔버는 같은 입력을 한 번만 푸는 `CliTestRosters.Generate`나 정해 둔 결과로 바꿔 끼웁니다.
- 솔버는 풀이 중 SIGINT를 스스로 가로채지 않게 합니다(`catch_sigint_signal:false`). 가로채면 Ctrl+C가 프로그램의 취소 처리를 거치지 않고 솔버가 그냥 멈춰, 저장 여부를 묻지 못합니다.
- 명령줄은 앱과 같은 데이터베이스를 쓰므로 앱이 열려 있어도 같이 씁니다. 연결을 여는 `BEGIN IMMEDIATE`와 제한 시간, 저장 때의 확인값(`RosterRevision`)이 그대로 지켜 주므로 명령줄에서 따로 잠그지 않습니다.

## 화면

- `MainWindow`는 위쪽 메뉴, 업데이트 알림, 쪽, 대화상자 자리, 알림을 묶을 뿐이고 쪽과 대화상자는 `Views/`의 UserControl 하나씩입니다. 쪽의 로직은 뷰모델에 두고, 화면 배치 계산은 Avalonia에 의존하지 않는 정적 클래스(`RosterGridLayout`, `WindowSizing`, `MonthStep`)에 두어 단위 테스트로 확인합니다.
- 모든 쪽은 `PageFrame`(버튼 줄, 내용, 12칸 중 3칸의 옆 창)을 씁니다. 옆 창은 `IsSidePanelOpen`으로 켜고 끄며, 열어도 내용의 크기 규칙은 닫은 너비로 계산합니다.
- 창 크기와 최소 크기는 `WindowSizing`이 정하고, 최소 창보다 작으면 `MinSizeScaler`가 배치는 최소 크기로 두고 내용만 같은 비율로 줄입니다.
- 근무표와 희망 휴무는 `RosterGrid` 하나를 씁니다. 칸마다 컨트롤을 만들면 45명 × 31일에서 배치와 스크롤이 느려지므로 보이는 칸만 `Render`에서 직접 그리고, 이름·날짜·일별 인원은 스크롤 위치와 상관없이 같은 자리에 그립니다. 격자에 넣는 내용은 `RosterGridSource`를 상속한 `ScheduleGridSource`(근무표)와 `WantedOffGridSource`(희망 휴무)가 담고, 격자는 뷰모델과 저장소를 모릅니다. 길이와 스크롤 위치는 장치 픽셀 정수로 다루고 그릴 때만 장치 독립 픽셀로 바꾸므로, 배율이 100%가 아니어도 칸과 줄이 장치 픽셀에 맞습니다(계산은 `RosterGridLayout`). 칸 안의 글자, 줄, 강조는 `Styles/Tokens.axaml`의 토큰을 자원에서 읽습니다.
- 격자는 칸마다 접근성 노드를 만들지 않습니다. 대신 키보드로 옮긴 칸의 이름(직원, 날짜, 근무 뜻, 규칙 위반 여부)을 격자의 이름으로 알립니다.
- 창 안의 대화상자는 `DialogHost` 하나가 맡습니다(너비 816과 608, 가운데만 스크롤, 아래 버튼 고정, 포커스 이동과 복귀, 계산하는 동안 Esc 막기). 내용은 `DialogContent`를 상속한 뷰모델이고 `DialogHost.axaml`의 데이터 템플릿이 모양을 정합니다. 확인 질문(`PromptViewModel`)도 같은 자리를 씁니다. 알림은 `ToastViewModel` 하나로, 버튼이 없으면 5초 있으면 10초 보입니다.
- 직원 화면의 뷰모델은 `StaffManagementViewModel`입니다. 목록과 검색은 `StaffSearch`(검색 글 읽기, 걸러내기, 제안)와 `StaffListLayout`(줄 높이)이 화면 없이 계산하고, 퇴사 처리, 삭제, 팀 관리는 `ViewModels/Staff/`의 `DialogContent`를 `DialogHost`에 띄웁니다. 팀 인원 점검은 `InfeasibilityDiagnostics.TeamStaffing`(`PreValidate`의 팀 인원, 역할 구성, 근무 용량 점검)을 그대로 불러 쓰고 화면에 인원 규칙을 두지 않습니다. 팀의 추가, 이름 바꾸기, 지우기는 `DatabaseService.SaveTeams`가 한 트랜잭션으로 저장하며 이름은 저장한 뒤의 모습으로 겹치는지 봅니다. 양식은 저장소의 오류를 그대로 보이고 입력을 지우지 않으며, 다른 화면으로 가도 뷰모델이 남아 입력을 잃지 않습니다. 희망 휴무 화면은 칸마다 저장하고 `SQLiteException`이면 칸을 바꾸지 않고 알림으로 알리며, 생성하기는 `RosterViewModel`의 흐름을 불러 같은 대화상자를 씁니다(`MainViewModel`).
- 근무표 화면의 뷰모델은 `RosterViewModel`(달, 격자, 옆 창), `RosterViewModel.Generation.cs`(생성하기부터 저장까지), `RosterViewModel.Files.cs`(내보내기와 불러오기)로 나뉩니다. 대화상자마다 `ViewModels/Roster/`에 뷰모델이 있고, 확인 필요 목록과 근무 횟수 차이의 계산은 화면과 상관없는 `RosterIssueFinder`가 합니다.
- 격자를 누르는 순서(칸을 먼저 정하고 포커스를 준다)는 `GridPress`가 정해 화면 없이 시험합니다.
- 새 버튼은 `Styles/Controls.axaml`의 플랫 템플릿 종류(`pri`, `del`, `warn`, `txt`, `sm`, `st`, `icon`)로 고르고, Material 테마의 버튼 템플릿을 쓰지 않습니다.

## 근무표 생성

`Services/Scheduler/`는 다음 순서로 동작합니다.

1. `InfeasibilityDiagnostics.PreValidate`가 입력만 보고 확실히 불가능한 조건을 찾습니다. 만들 수 있는 근무표를 막지 않도록 필요조건만 검사합니다. 막는 항목마다 고칠 방법(`PreValidateAdvice`)은 `PreValidateAdvisor`가 같은 필요조건의 식을 거꾸로 풀어 계산하고(`PreValidateDetailed`가 문장과 함께 돌려줌), 막는 판단은 바꾸지 않습니다. 화면(`PreCheckIssue.Describe`)과 명령줄(`PreCheckTexts.CliLines`)은 권고를 문장에서 읽지 않고 `PreValidateAdviceKind`로 받습니다. 사전 점검에 새 점검을 더하면 같은 식으로 권고를 더하고 `PreValidateAdviceTests`에 손으로 센 양과 "권고만큼 적용하면 풀리고 하나 덜 하면 막힘" 시험을 더합니다.
2. 휴무 합계가 휴무 기준(토요일과 일요일 수 + 1일)의 합보다 모자란 달은 `RelaxationPlanner`가 허락한 완화를 정해진 순서(`먼저 쓸 완화`, 다른 완화, 둘 다)의 단계(`RelaxationStage`)로 돌려주고, 허락했으면 연속 근무일 늘리기를 더한 같은 단계들을 모두 그 뒤에 붙입니다(연속 근무일 늘리기는 설정으로 순서를 바꿀 수 없는 마지막 묶음입니다. 저장된 `relax-first`가 `run`이나 알 수 없는 값이면 기본값으로 읽습니다). 엔진은 연속 근무일 늘리기 여부로 시도를 묶음(`RelaxationPlanner.Segments`)으로 나누어 묶음마다 모든 단계를 다음 달 이어 가기와 함께 먼저 풀고, 하나도 없을 때만 그 조건 없이 같은 순서로 다시 풀며, 묶음의 모든 시도가 불가능으로 증명되어야 다음 묶음으로 갑니다(연속 근무일 늘리기를 쓰는 시도는 앞선 시도가 증명된 불가능일 때만 풉니다). 연속 근무일 늘리기를 쓴 단계는 첫 근무표를 찾은 뒤 4일을 넘는 연속 근무를 가장 적게 하는 근무표를 먼저 찾아(`RefineRuns`) 그 값을 공정성 모델의 상한으로 둡니다. 공정성 목적과 허용치는 그대로입니다. 휴무 줄이기가 든 단계는 한 사람의 줄임 상한을 1일부터 한도까지, 상한마다 줄어드는 사람 수의 상한을 가장 작은 수부터 늘려 가며 풉니다. 합계가 모자라지 않은 달은 휴무 기준 완화 단계를 두지 않고, 허락했으면 완화 없는 시도가 불가능으로 증명된 뒤 연속 근무일 늘리기를 시도합니다. 수치는 `RosterMath.PlanOffDays`가 한 곳에서 정하고 모델, 사전 점검, 진단이 같은 값을 씁니다. `RosterModel.Build`가 모든 규칙을 CP-SAT 제약으로 옮기고, `CpSatSchedulerEngine`이 목적함수 없이 첫 근무표를 찾습니다. 먼저 다음 달 첫 `CpSatSolverSettings.LookaheadDays`일을 같은 코드로 이어 붙인 모델(`Build`의 `lookaheadDays`)을 계산량 `LookaheadBudget`으로 풉니다(`BuildLookahead`). 그 근무표가 없거나 계산량을 다 쓰면 미리 보기 없이 한도 없이 풀고(`BuildFeasibility`) `ScheduleResult.NextMonthNotGuaranteed`를 켭니다. 미리 보는 날은 날 단위 규칙만 `horizon`(이번 달 일수 + 미리 보는 날)까지 적용하고, 월 단위 규칙(리더 밤 4회, 월 휴무 균등, 근무 횟수, 공정성 목적)은 이번 달 일수까지만 셉니다. 다음 달 희망 휴무는 요청에 있을 때만 쓰고, 미리 보는 날은 결과에 담지 않습니다. 사전 점검, 진단 모드, 규칙 검사기는 미리 보는 날을 모릅니다. 취소는 두 풀이 모두에서 듣습니다. 이번 달이 불가능한 입력은 불가능 진단 전에 미리 보기 풀이에서 최대 `LookaheadBudget`만큼 계산을 먼저 씁니다. 미리 보기 풀이의 실패는 `JudgeLookahead`가 판단하며 불가능 판정은 미리 보기 없는 풀이만 내립니다. 첫 근무표와 공정성 모델은 `BuildPhaseModels`가 같은 미리 보기 일수로 만듭니다. 팀 수를 고정하는 코드를 새로 넣지 않습니다. 팀 목록은 `ScheduleRequest.Teams`가 지운 팀까지 담고, 엔진·사전 점검·로그는 `ScheduleRequest.MonthTeams`, 규칙 검사기는 `TeamRoster.Resolve`로 그 달의 같은 팀 집합을 얻습니다. 미리 보는 날에는 다음 달에 있는 팀만 채웁니다(`RosterModel.Build`). 일하는 직원이 가리키는데 목록에 없는 팀은 번호로 덧붙입니다. 팀이 둘일 때의 모델은 팀을 고정하던 때와 같아야 합니다(변수와 제약의 수가 `VariableTeamsTests`에 고정되어 있습니다).
3. 근무표가 없다고 증명되면 `FindConflicts`가 사용자가 바꿀 수 있는 조건마다 켜고 끄는 변수를 붙여 다시 풀고, 함께 지킬 수 없는 조건을 직원 이름과 희망 휴무 날짜로 알려 줍니다. 이 모델은 허락한 완화를 모두 합친 것(`RelaxationPlanner.Loosest`: 휴무 범위는 가능한 단계의 합집합, M은 월·금에 0~1명, 연속 근무 한도 4인 직원은 30일)이라 `먼저 쓸 완화` 설정과 상관없이 같은 답을 냅니다. 계산량은 `ConflictSearchBudget`이고, 가장 작은 묶음이라는 보장은 없습니다. 이 안에 좁히지 못하면 완화 단계마다 따로 `FindConflictsPerStage`가 짧은 계산량으로 찾아 어느 완화를 쓴 경우인지 밝힙니다.
4. 공정성 목적을 더해 처음부터 다시 풉니다(`BuildFairness`). 첫 근무표와 같은 미리 보기 설정으로 만듭니다. 첫 근무표를 힌트로 주면 탐색이 그 근처에 묶여 같은 계산량에서 덜 공정하므로 힌트로 쓰지 않고, 이 단계가 근무표를 내기 전에 끝날 때만 첫 근무표를 씁니다. 공정성 보장 허용치(`absolute_gap_limit`) 안에서 증명되거나 공정성 단계의 계산량(`FairnessBudget`)을 다 쓰면 끝나고, 보통 단계는 해를 찾을 때마다 `MaxFairnessSpread`가 1 이하인지 보고 멈춥니다. 끝난 이유는 `ScheduleResult.StopReason`에 담습니다. 공정성 모델의 목적은 근무별 횟수 편차와 총 근무일 편차(`FairnessObjective`)뿐이고, 허용치와 계산량은 이 목적만 보고 정합니다.
   그다음 멈추지 않았으면 `RefineSingletonNights`가 하루짜리 밤 묶음을 줄이는 마지막 다듬기를 따로 풉니다. `BuildRefinementModel`은 같은 규칙과 미리 보기 일수로 새 모델을 만들고, 연속 근무일 늘리기를 쓴 경우 4일을 넘는 날수와 사람이 정하는 연속 근무 비용을 공정성 다듬기가 고른 근무표의 값 이하로 묶고, 같은 가중치의 공정성 목적식을 고른 근무표의 실제 값(`FairnessObjectiveValue`) 이하로, 비교 그룹마다 근무 횟수 차이를 고른 근무표의 가장 큰 차이 이하로 묶은 뒤 하루짜리 묶음 변수(`AddSingletonNightPenalties`)의 합만 줄입니다. 고른 근무표의 모든 근무 변수(미리 보는 날 포함, `RosterModel.Snapshot`)를 힌트로 주고, 같은 시드와 워커로 `RefinementBudget`(공정성 계산량 × `RefinementShare`, 많아도 `MaxRefinementBudget`)만큼 풉니다(`BuildRefinement`). 근무표를 바꾸는 조건은 `ImprovesRefinement`이며, 하루짜리 묶음 수(`CountSingletonNights`)와 공정성을 솔버의 보조 변수가 아니라 근무표에서 직접 다시 잽니다. 바꾼 근무표만 중간 결과로 알리므로 화면에 마지막으로 보인 근무표가 돌려주는 근무표와 같습니다. 풀이가 실패하거나 아무것도 찾지 못하면 고른 근무표를 그대로 쓰고, 끝난 이유는 공정성 단계의 것입니다. 완화 단계와 미리 보기 조건을 그대로 전달하고, 기준이 되는 평균 근무일도 `M`을 없앤 단계에 맞춥니다. 새 근무표의 공정성 목적값은 마지막으로 받아들인 값보다 커지지 않습니다. `ProgressLog`는 돌려줄 공정성 근무표가 마지막으로 알린 것과 다르면 다시 알리고, `SingletonRefinement`는 멈춘 뒤 도착한 후보를 버립니다.
5. `Verify`가 `RosterValidator`로 결과를 다시 검사합니다. 쓴 완화는 모델이 아니라 최종 근무표에서 세어(`RelaxationPlanner.Used`) `ScheduleResult.Relaxation`에 담고, 검사기는 `relaxation` 인수로 받은 그 기록만큼은 위반으로 보지 않습니다(저장된 근무표는 부가 정보의 `Relaxations`). 모델에서 빠진 규칙을 찾는 안전망이므로 모델 코드를 함께 쓰지 않고, 하드 제약 위반이 있으면 근무표 대신 내부 오류를 돌려줍니다. `ValidateRoster`의 `rules`는 필수 인수라 호출하는 곳이 규칙 모음을 직접 밝힙니다. 저장된 근무표를 검사할 때는 `RosterRuleSets.For`(저장된 정보의 지문 접두사)가 정한 값을 넘기고, 이 판단을 하는 곳은 여기뿐입니다(`RosterFingerprint.Matches`도 접두사를 읽지만 정보가 바뀌었는지만 견줍니다). 불러온 파일은 저장될 근무표이므로 `Current`로 검사합니다. 2.1.0에서 더한 하드 제약(밤 근무 묶음 사이 근무일, 밤 근무 7회, 근속 순서, 휴무 기준)은 `RosterRuleSet.Current`에서만 검사하고, 이후 새 하드 제약을 옛 근무표에 적용하지 않기로 하면 같은 방식으로 규칙 모음을 나눕니다. 새로 만든 근무표의 저장 전 검사는 언제나 `Current`입니다. 근속 순서는 새로 만든 근무표의 저장 전 검사에서만 선택된 추가 밤 근무자(`leaderNightDelegates`)끼리 견주고, 저장했거나 불러온 근무표(`savedRoster`)는 선택을 알 수 없어 밤 근무가 1회 이상인 사람끼리만 견줍니다.

만들기 설정은 `ScheduleRequest.Options`(`GenerationOptions`)로 받습니다. `CpSatSolverSettings.Validate`가 범위를 확인하고 `Resolve*`가 자동값을 채웁니다. 설정에 하드 제약을 끄거나 바꾸는 항목을 두지 않습니다.

끝나는 조건은 PC 속도와 상관없어야 합니다.

- 벽시계 한도(`max_time_in_seconds`)를 쓰지 않습니다. 느린 PC에서 근무표를 찾기 전에 멈추게 됩니다.
- 계산량은 CP-SAT의 결정적 시간(`max_deterministic_time`)입니다. 여러 워커에서는 워커마다 따로 세는 것에 가깝게 동작해, 실제로 쓰는 결정적 시간의 합은 정한 값의 몇 배이고 실행마다 조금씩 다릅니다. 그래도 한 일의 양으로 끝나므로 코어가 적거나 느린 PC는 더 오래 걸릴 뿐 비슷한 만큼 탐색합니다.
- 워커 수는 코어 수와 상관없이 8 이상(`ResolveWorkerCount`)이라, 2코어와 8코어 PC가 같은 탐색 구성을 씁니다. 만들기 설정으로 워커 수를 줄이면 쓰는 결정적 시간도 함께 줄어 빨리 끝나지만 공정성이 달라집니다.
- 여러 워커로 풀면 같은 입력과 시드여도 워커 사이의 순서에 따라 다른 근무표가 나올 수 있습니다. 같은 근무표를 다시 만들려면 시드를 고정하고 워커를 1로 정합니다.
- 첫 근무표 단계에는 한도가 없습니다. 새 규칙이나 입력을 추가하면 불가능한 입력의 증명이 오래 걸리지 않는지 확인하고, 오래 걸리면 그 필요조건을 사전 점검에 더합니다.
- 테스트는 PC 속도와 탐색 경로에 기대지 않습니다. 작업이 하나이고 시드가 같아도 운영체제가 다르면 다른 근무표가 나올 수 있습니다. 끝나는 이유를 시험할 때는 계산량을 아주 작거나 넉넉하게 정해 결과가 하나로 정해지게 하거나, 직접 만든 근무표를 씁니다.

공정성은 비교 그룹 안에서 근무별 횟수를 고르게 나누는 것입니다. 밤 근무(`N`)는 같은 팀 추가 밤 근무자 중 근속 월수가 같은 사람끼리만 비교합니다. 근속이 다른 사람 사이의 횟수는 하드 제약(같은 팀 추가 밤 근무자의 근속 순서, 1인 월 7회)이 정하고, 근속 순서와 월 7회 제한은 `RosterModel.Build`, `RosterValidator`, `FindConflicts`의 조건 묶음에 있습니다. `InfeasibilityDiagnostics.PreValidate`는 근속 순서 자체를 검사하지 않고, 추가 밤 근무자의 근속 월수가 입력되어 있는지와 7회·밤 근무 간격 규칙으로 본 인원 수용량만 필요조건으로 확인합니다. 모든 날의 근무를 요일과 상관없이 똑같이 세고, 주말만 따로 나누는 항목은 두지 않습니다. 직원별 총 근무일 수는 휴무를 고르게 나누는 하드 제약이 이미 맞춥니다. 하루짜리 밤 근무 묶음 자체는 선호 조건일 뿐이라 규칙 검사기가 위반으로 세지 않습니다. 다만 묶음 사이 근무일과 밤 근무 뒤 이틀 휴무 규칙은 하루짜리 묶음에도 똑같이 적용됩니다.

| 근무 | 비교 그룹 |
|---|---|
| `D` | 팀 안의 일반·신규, 모든 팀의 리더 |
| `E` | 팀 안의 일반·신규 |
| `N` | 팀마다, 선택한 추가 밤 근무자 중 근속 월수가 같은 사람끼리(둘 이상인 묶음마다 하나). 저장된 근무표에서는 그 달에 `N`이 1회 이상인 리더가 아닌 직원을 추가 밤 근무자로 본다 |
| `M` | 모든 팀의 일반·신규, 모든 팀의 리더 |

첫날은 해당 직원의 전월 마지막 날 근무가 저장되어 있고 밤 근무가 아닐 때만 세며 마지막 날은 세지 않습니다(`FirstSingletonDay`, 모델과 `CountSingletonNights`가 함께 씁니다). 전월 근무표가 없어서 채운 휴무는 알려진 근무로 보지 않습니다. 만들기 저장 잠금에서는 이 여부를 고른 리더가 아닌 추가 밤 근무자에 한해 비교하며, 불러오기와 불가능 원인에는 쓰지 않습니다. 첫 근무표 모델, 공정성 모델, 규칙 검사기에는 이 선호를 넣지 않습니다. 공정성 모델의 목적 계수와 마지막 다듬기 모델의 제약·목적은 `ObjectiveCoefficientTests`가 고정하고, 다듬기의 동작(공정성을 잃지 않음, 바꾸는 조건, 멈춤)은 `SingletonRefinementTests`가 확인합니다.

| 단계 | 목적 |
|---|---|
| 공정성 다듬기 | 근무별 횟수 편차와 총 근무일 편차에 기존 가중치 적용 |
| 마지막 다듬기 | 고른 근무표의 공정성 목적값과 최대 차이, 연속 근무일 늘리기를 쓴 경우의 연속 근무 비용을 넘지 않으면서 하루짜리 밤 묶음 수 감소 |

## 오류 처리

예상한 실패는 오류 객체(`Services/Errors/AppError.cs`)로 다루고, 형식과 보여 주는 방법은 한곳에 모으되 내용은 기능마다 둡니다. 저장, 설정, 파일(엑셀), 근무표 만들기, 직원 등록, 팀 오류가 이 방식입니다.

- `AppError`는 코드, 심각도, 화면용 값(`Screen`), 로그용 값(`Log`), 원인 예외(`Cause`)를 담습니다. 코드는 `file.import-empty`처럼 `기능.이름` 꼴의 고정 문자열이고, 한번 정하면 뜻을 바꾸거나 다른 곳에 다시 쓰지 않습니다.
- 기능별 코드와 값은 `Services/Errors/StorageErrors.cs`, `SettingsErrors.cs`, `FileErrors.cs`, `GenerationErrors.cs`, `StaffErrors.cs`, `TeamErrors.cs`에 둡니다. 서비스는 코드와 값만 정하고 문구를 만들지 않습니다. 새 오류는 해당 기능의 파일에 코드와 만드는 함수를 더하고 `ErrorObjectTests`의 표에 코드와 문구를 적습니다.
- 문구는 화면 쪽 `ViewModels/Errors/`의 기능별 파일(`StorageErrorTexts.cs`, `SettingsErrorTexts.cs`, `FileErrorTexts.cs`, `GenerationErrorTexts.cs`, `StaffErrorTexts.cs`, `TeamErrorTexts.cs`)이 만듭니다. `ErrorTexts.Describe`는 코드로 어느 파일의 문구인지만 가릅니다. 모든 문구를 한 파일에 모으지 않습니다.
- 문구는 구체적으로 씁니다. 직원 이름, 날짜, 건수, 경로를 값으로 담아 문구에 그대로 넣습니다. 이름이나 숫자가 빠지지 않는지 테스트로 확인합니다.
- 화면용 값과 로그용 값을 나눕니다. 로그용 값에는 직원 이름과 팀 이름 대신 ID만 담고 파일 경로는 담지 않습니다. 규칙 검사기의 규칙 이름도 로그에 남으므로 팀 이름을 넣지 않습니다. 예외 메시지에도 경로가 들어갈 수 있으므로, 로그에는 `Cause`의 메시지를 빼고 종류와 HResult, 호출 위치만 남깁니다.
- 예상한 실패만 오류 객체로 바꿉니다. 파일이 잠겼거나 저장소가 거부한 것처럼 일어날 수 있는 실패가 대상이고, 예상하지 못한 예외는 바꾸지 않고 원본 그대로 둡니다. 어쩔 수 없이 모든 예외를 잡는 곳(근무표 저장, 직원 삭제, 솔버 호출)은 앱이 멈추지 않게 하려는 것이므로, 오류의 `Cause`에 원본 예외를 담습니다.
- 근무표를 만들 수 없다는 결과와 규칙 위반 경고는 오류가 아니라 결과입니다. 오류 객체에 담지 않습니다. 모든 규칙을 지키는 근무표가 없음, 사전 점검 실패, 부딪히는 조건 목록, 사용자가 멈춤, 규칙 경고, 가져오기 안내가 여기에 듭니다. 이런 결과는 `ScheduleResult.ErrorMessage`와 `DiagnosticBottlenecks`에 문장으로 담고, 설정 오류, 솔버 모델 결함, 규칙 검사기의 위반처럼 프로그램이나 설정의 잘못일 때만 `ScheduleResult.Error`에 오류 객체를 담습니다. 화면은 `Error`가 있으면 그 문구를, 없으면 `ErrorMessage`를 보여 줍니다. 원인 목록(`DiagnosticBottlenecks`)은 오류 객체에 넣지 않습니다.
- 규칙 검사에서 나온 위반을 담는 오류는 로그용 값에 건수, 위반한 직원의 ID, 규칙 이름만 남기고 이름과 메시지는 남기지 않습니다.
- 저장소 읽기의 실패(`SQLiteException`)는 작업의 경계(달 이동, 다시 불러오기, 생성하기 시작, 계산 뒤 결과 처리, 파일 불러오기)에서 `StorageErrors.ReadRosterFailed`로 알립니다. 그 작업이 띄운 대화상자를 닫고 아무것도 저장하지 않으며, 근무표를 읽지 못한 화면은 '읽지 못함'(`RosterViewModel.IsUnread`)으로 둡니다. 저장한 뒤의 읽기 실패는 '저장됨 · 표시 못 함'(`IsSavedNotShown`)입니다. 다른 예외는 예상하지 못한 것이므로 잡지 않습니다. 시험은 `ReadFailureTests`처럼 읽기를 계속 실패시키는 저장소로 합니다.
- 상태 줄에는 `RosterViewModel.ShowError`로 보여 줍니다. 이때 원인 목록은 이 오류를 위해 비우므로, 이전 실패의 원인이 새 오류 밑에 남지 않습니다. 직원 관리 화면은 `ErrorTexts.Describe`의 결과를 상태 줄에 씁니다.
- 입력칸 옆의 짧은 안내는 오류 객체로 다루지 않습니다.

## 진단 로그

버그를 추적하려고 일정량만 보관하는 로그입니다(`Services/Logging/`). 사용자에게 보이는 기능이 아니므로 화면은 건드리지 않습니다.

- `AppFolders.Data/logs`에 씁니다. `DiagnosticFileStore`가 코드로 구성한 NLog FileTarget이 새 줄을 UTF-8로 덧붙이고, 파일이 10MB에 닿으면 이름을 바꾸는 대신 `diagnostic-v2_00000001.log`처럼 다음 파일을 엽니다. 파일 크기는 마지막 한 줄만큼 넘을 수 있지만, 다음 파일을 열지 못해도 가득 찬 파일에 계속 쓰지 않습니다. `RetryingTargetWrapper`는 쓰기에 실패하면 최대 세 번 더 시도합니다.
- 한 사건은 한 줄입니다: `2026-12-24T10:15:30.123+09:00 ERROR storage.save-roster-failed pid=1234 severity=Error year=2026 ...`(현지 시각과 오프셋, 수준, 사건 이름이나 오류 코드, `pid`, `키=값`). 값에 공백, 따옴표, 줄바꿈, 제어 문자가 있으면 따옴표로 묶고 이스케이프하며 너무 긴 값은 자릅니다. 사건 이름과 키는 영문, 숫자, `.`, `-`, `_`만 남깁니다.
- 남기는 것: 시작(버전, 운영체제, 아키텍처, 프로세서 수)과 정상 종료, 화면에 보인 모든 `AppError`(코드, 심각도, `Log` 값, `Cause`와 그 안쪽 예외의 종류, HResult, 호출 위치, `SQLiteException`이면 결과 코드 이름 `exN.sqlite`), 앱을 끝내거나 잃어버릴 처리하지 않은 예외(`AppDomain`, 관찰되지 않은 작업, Avalonia 화면 스레드), 근무표 만들기마다 한 줄 요약(`generation.done`: 달, 직원 수, 팀 수, 희망 휴무 수, 추가 밤 근무자 수, 공정성 단계, 작업 수, 시드, 걸린 시간, 끝난 모양과 이유), 엑셀 불러오기 성공(`roster.imported`: 달, 맞춘 직원 수, 건너뛴 행 수. 파일 이름은 없음), 업데이트 확인·설치 실패.
- 남기지 않는 것: 직원 이름과 팀 이름(ID만), 파일 경로, 예외 메시지, 화면 문구, 근무표 내용. 호출 위치는 소스 경로를 빼고 파일 이름과 줄 번호만 남깁니다. 새 오류의 `Log` 값에도 이름과 경로를 담지 않습니다.
- `DiagnosticLog`는 별도 스레드에서 한 번에 최대 64줄을 보냅니다. 같은 수준의 경고나 오류는 사건 이름 또는 오류 코드별로 10초 동안 첫 줄을 남기고, 나머지는 `summary="N회 반복"` 한 줄로 요약합니다. 처리하지 않은 예외와 정상 사건은 요약에서 제외합니다. 대기열(2,000줄)이 차거나 재시도 뒤에도 쓰지 못한 줄은, 다음에 쓸 수 있을 때 `log.dropped`의 `queue`와 `write`로 셉니다. 종료와 처리하지 않은 예외에서는 `Flush`로 기다립니다. 같은 예외 객체는 한 번만 기록합니다. 공개 메서드는 예외를 던지지 않습니다.
- 파일에 쓰거나 크기를 재고 롤링하거나 지우는 중 다른 프로세스가 끼어들지 않도록, 앱과 명령줄은 `diagnostic.lock`의 OS 잠금 안에서 한 묶음을 쓰고 파일을 닫은 뒤 정리합니다. 잠금 파일은 앱과 명령줄이 함께 쓰므로 정리 대상에서 제외합니다. `diagnostic.log`와 `diagnostic-시각-프로세스-번호.log`(2.0.0)도 같이 정리합니다. 마지막 수정 시각이 365일을 지난 파일은 쓰기 전에, 전체 100MB를 넘긴 파일은 쓰고 나서 오래된 것부터 지웁니다. 용량을 줄일 때는 지금 쓰는 파일을 지우지 않으며, 지울 수 없는 파일로 이미 한도에 닿으면 더 새로운 파일도 지우지 않습니다. 쓰기가 없어도 실행 중에는 1분마다 확인합니다. 지우지 못한 파일이 달라지면 `log.prune-failed`에 건수만 남깁니다. 정리할 때마다 다시 지워 보지만 같은 실패는 반복해서 기록하지 않습니다.
- 테스트와 화면 미리 보기는 로그를 끈 채(`DiagnosticLog.Off`) 만듭니다. 뷰모델은 `DiagnosticLog`를 생성자로 받고, 받지 않으면 아무것도 쓰지 않습니다. 사용자 폴더를 여는 것은 `Program.Main`뿐입니다.
- 새 사건은 고정된 이름을 쓰고, 직원이나 경로가 값에 섞이지 않는지 `DiagnosticLogTests`의 전체 파일 검색 테스트로 확인합니다.

## 작업 원칙

- 고치기 전에 관련 코드, 모델, 뷰모델, 화면, 프로젝트 파일, 테스트를 먼저 읽습니다.
- 변경은 해당 동작을 맡은 계층에서 가장 작게 합니다. 공용 계약을 바꾸면 모든 호출부와 테스트를 함께 고칩니다. 작업과 관계없는 변경은 건드리지 않고 주변 코드의 관례를 따릅니다.
- 패키지나 프레임워크 버전을 가정하지 말고 프로젝트 파일을 확인합니다. 기존 의존성을 몰래 낮추거나 바꾸지 않습니다.
- NativeAOT와 호환되게 씁니다. 리플렉션 중심 API, 런타임 코드 생성, 동적 어셈블리 로딩, 소스 생성이 아닌 직렬화기는 피하고, 꼭 필요하면 작은 어댑터 뒤에 두고 AOT에서 확인합니다.
- 제약 때문에 근무표가 나오지 않으면 제약을 약하게 만들지 않습니다. 사전 검사와 진단을 개선해 충돌하는 입력을 알려 줍니다.
- 요구사항에 적힌 기술·버전과 프로젝트 설정(csproj, `global.json`)이 다르면 프로젝트 설정을 기준으로 삼고 차이를 알립니다. 도메인 규칙은 코드가 아니라 [requirements.md](requirements.md)가 기준입니다.
- `bin/`, `obj/` 출력은 고치지 않습니다.

## 검증

바꾼 부분에 가장 가까운 검사부터 실행하고 필요한 만큼 넓힙니다.

- 빌드와 테스트: 위 명령. 빌드 경고 0을 유지합니다.
- 휴무 기준이나 완화를 바꾸면: `ConsecutiveRelaxationTests`(한도 30일 모델, 4일 직원만 늘림, 4일 초과 날수 최소화, 증명된 불가능에서만 사용, 규칙 검사기의 기록, 월말 이월, 사전 점검, 불러오기 추정), `OffDayRelaxationTests`(수치, 시도 순서, 모델의 한도와 사람 수 상한, `M` 없애기와 미리 보는 날, 규칙 검사기의 완화 기록, 사전 점검, 이월), `RelaxationSettingsTests`, `RosterRelaxationStorageTests`(완화 기록 열이 없는 이전 파일), `RelaxationFlowTests`(대화상자 선택, 자동, 일별 인원 경고), `CliRelaxationTests`
- 솔버를 바꾸면: 역할 제한, 일별 인원, 희망 휴무 우선, 희망 휴무 전날 밤 근무 금지, 월 휴무 균등, 이월(밤 근무 뒤 휴무만 이어졌는지 포함), 밤 근무 후 휴무, 밤 근무 묶음 사이의 근무일(전월 말과 미리 보는 날 포함), 근무 전환, 신규 직원 짝, 추가 밤 근무자, 시드 변화, 불가능 진단, 끝나는 이유, 결과 검사 테스트
- 설정이나 색을 바꾸면: 기본값, 다시 시작 뒤 같은 값, 계산 중에 바꾼 값은 다음 만들기에만 적용, 읽을 수 없는 저장 값(기본값으로 읽고 고치지 않음), 소수점 쉼표 문화권에서도 같은 저장 값, 한꺼번에 되돌리다 실패하면 아무것도 바뀌지 않는지, 저장 실패, 화면과 엑셀의 같은 기본색, 바꾼 색이 남는지, 만들기 설정으로 전달되는지 테스트
- 화면을 바꾸면: 격자 크기 규칙 시험(목업의 수치와 같은지), 자동 저장, 생성하기 대화상자(막는 것, 전월 근무표 없음, 덮어쓰기 경고)와 계산 중 취소·지금 저장, 직원 삭제 질문, 저장 실패와 다시 저장, 다시 열었을 때 저장된 근무표와 경고 테스트. 직원 화면은 검색 조건(공백·쌍점이 든 팀 이름, 같은 이름의 지운 팀), 입력을 잃지 않는 흐름, 팀 저장의 한 트랜잭션(이름 맞바꾸기, 저장소 거부)을 시험합니다. 시안과 자리를 견주는 확인은 화면 모습만 보고 하지 않고 시안과 앱의 컨트롤 자리를 숫자로 견줍니다
- 엑셀을 바꾸면: 값, 색상, 집계 행 왕복 테스트
- 뷰모델 테스트를 쓰면: 흐름을 기다리는 테스트는 `[UiFact]`로(매개변수가 있는 테스트는 `[UiTheory]`로, 자료 한 줄마다 따로) 씁니다. 테스트 본문, await 뒤의 코드, 솔버가 알리는 중간 결과(`Progress<T>`)가 앱의 화면 스레드처럼 테스트마다 한 스레드에서 차례로 실행되므로 서로 겹치지 않습니다. 이 스레드를 `.Wait()`·`.Result`로 막지 말고 await를 씁니다. 솔버가 필요 없는 테스트는 `ControlledGenerator`로 솔버를 바꿔 끼우고, 규칙을 지키는 근무표만 필요하면 `TestRosters.Solved`나 `TestRosters.Generate`(내부의 `TestRosters.SolveOnce`가 같은 입력은 진짜 CP-SAT로 한 번만 풂)를 씁니다. 대화상자를 기다리는 곳은 `TestRosters.Within(task, host)`·`WaitUntil(조건, host)`처럼 대화상자를 띄우는 곳을 함께 주세요. 대답할 대화상자에 아무도 대답하지 않으면 5분을 기다리지 않고 몇 초 안에 대화상자 종류와 제목을 밝히며 실패합니다. `[UiFact]` 안에서 화면 스레드를 5분 넘게 막으면 감시자가 그 시험을 정상 종료와 같은 메시지 흐름으로 정확한 이름의 실패로 알리고(콘솔과 TRX 모두), 같은 시험 모음의 다음 `[UiFact]`·`[UiTheory]` 시험은 멈춘 본문이 끝나기 전에는 실행하지 않고 "앞선 시험이 아직 끝나지 않아" 실패시켜 본문끼리 겹치지 않습니다(일반 `[Fact]` 시험과 클래스·모음의 정리는 붙잡지 않습니다). 이 동작은 `UiWatchdogTests`가 환경 변수 `NURSE_SCHEDULER_TEST_STALLED_SECONDS`로 한도를 줄인 자식 `dotnet test`에서 일부러 멈추는 `UiWatchdogProbe`를 실행해 검증합니다(`UiWatchdogProbe`는 `NURSE_SCHEDULER_UI_WATCHDOG_PROBE=1`이 없으면 건너뜁니다. 직접 실행하지 않습니다). 규칙만 보는 솔버 테스트는 `TestRosters.Quick()`처럼 작업 하나와 작은 계산량으로 풉니다. 기다림의 한도(`TestRosters.Stalled`)는 멈춘 것을 알아차리는 용도라서 PC 속도에 따라 정상 테스트가 실패하지 않도록 넉넉하게 둡니다.
- 진단 로그를 바꾸면: `DiagnosticLogTests`에 더해 `dotnet publish tests/DiagnosticLogProbe -c Release -r <RID>`로 게시하고 `NurseScheduler.DiagnosticLogProbe`를 실행합니다. 실제 프로세스 둘로 공유 쓰기, 롤링, 보관 한도를 확인합니다.
- 게시나 트리밍에 영향이 있으면: 해당 RID의 NativeAOT 게시. 확인하지 못한 AOT·플랫폼 가정은 따로 알립니다.

## OR-Tools native

배포 파일에는 공식 runtime 패키지(SCIP, HiGHS 등 포함, RID당 약 55~76MB) 대신, OR-Tools를 같은 버전으로 다시 빌드해 CP-SAT에 필요한 부분만 담은 `google-ortools-native`(약 7~11MB)가 들어갑니다. 공식 패키지가 없는 win-arm64도 이 방식으로 지원합니다.

- 빌드: `native/ortools-sat/build.sh`(Linux, macOS), `build.ps1`(Windows)가 RID별로 빌드합니다. 처음부터 빌드하면 Linux 4코어 기준 약 1시간, Windows는 더 걸립니다. CI는 캐시를 쓰지 않고, OR-Tools 버전마다 한 번 빌드해 GitHub 릴리즈 `ortools-native-<버전>`(예: `ortools-native-v9.15`)의 에셋(`google-ortools-native-<버전>-<rid>.tar.gz`, `SHA256SUMS`)으로 게시합니다.
- 받기: `release.yml`의 `test`와 `package` job은 `native/ortools-sat/fetch.sh`로 그 에셋을 받아 저장소에 커밋된 `native/ortools-sat/SHA256SUMS`와 SHA-256을 대조합니다. 에셋이 없거나 해시가 다르면 실패하고 다시 빌드하지 않습니다. 로컬에서도 `native/ortools-sat/fetch.sh <rid>`로 같은 파일을 받을 수 있습니다.
- 버전은 `native/ortools-sat/ORTOOLS_VERSION` 한 곳에서 고정합니다(빌드 스크립트 기본값, `fetch.sh`, 워크플로가 읽습니다). 태그별 기대 커밋은 `native/ortools-sat/ORTOOLS_COMMITS`에 둡니다.
- 게시: Actions의 `OR-Tools native`(`.github/workflows/ortools-native.yml`)를 수동 실행합니다. 릴리즈 게시는 master에서 실행한 경우에만 하며(다른 브랜치는 아티팩트까지만), 5개 RID를 빌드해 Pre-release(Latest 아님)로 올리며, 같은 태그의 공개 릴리즈가 있으면 덮어쓰지 않고 실패합니다. 실행 요약에 나오는 `SHA256SUMS`를 `native/ortools-sat/SHA256SUMS`에 커밋해야 CI가 통과합니다. 앱 릴리즈가 아니므로 `v*` 태그와 `releases.<채널>.json`이 없고, 앱 업데이트는 이 릴리즈를 건너뜁니다. 다만 앱이 보는 최근 10개 릴리즈에는 포함되므로 `releasing.md`의 개수 한도에 함께 셉니다.
- 로컬 확인: `native/ortools-sat/build.sh`(Windows는 `build.ps1`)로 만든 뒤 `dotnet test NurseScheduler.slnx -p:OrToolsSatOnly=true`.
- 사용: `-p:OrToolsSatOnly=true`로 빌드하면 `NurseScheduler/OrToolsSatOnly.targets`가 공식 runtime 자산 대신 `NurseScheduler/native/<RID>/`의 파일을 씁니다. 기본값은 `false`(공식 패키지)입니다.
- `osx-x64`는 교차 빌드를 지원하지 않아 공식 runtime 패키지를 씁니다.
- `Google.OrTools`를 올리는 순서: ① PR로 `native/ortools-sat/ORTOOLS_COMMITS`에 새 `태그 커밋` 줄을 추가합니다(build.sh·build.ps1은 이 표에 없는 태그를 빌드하지 않고, 커밋이 다르면 실패합니다). ② master에서 `OR-Tools native` 워크플로를 새 버전 입력으로 실행해 에셋을 게시합니다. ③ PR로 csproj, `OrToolsSatOnly.targets`의 `OrToolsVersion`, `ORTOOLS_VERSION`을 바꾸고 `SHA256SUMS`에 새 줄을 더합니다(이전 버전 줄과 함께 있어도 됩니다).
- Windows native는 MSVC 동적 런타임(`/MD`)을 써서 VC++ 2015–2022 재배포 패키지(`VCRUNTIME140`, `MSVCP140`)가 필요합니다. 공식 패키지와 같은 조건입니다.
- 지원 CPU 하한은 x86-64-v2(SSE4.2, POPCNT)이고, 현재 빌드는 컴파일러 기본값(x86-64-v1)입니다. v3(AVX2) 이상을 요구하도록 올리지 않습니다. 병원 사무용 저가 CPU에는 AVX2가 없는 경우가 많아 앱이 시작하자마자 종료됩니다.

## 릴리즈

버전 규칙과 릴리즈 절차는 [releasing.md](releasing.md)를 참고하세요.

## 기여

외부 기여는 PR로 받습니다.

- 외부 기여자의 변경은 PR로만 반영되며, 필수 검사(`Build and test`, `Package <rid>` 6개)를 통과한 뒤 저장소 소유자가 병합합니다.
- 저장소 관리자는 규칙을 우회해 `master`에 직접 푸시합니다. 이때 검사는 푸시 뒤에 실행되고, 실패하면 릴리즈를 만들지 않습니다.
- PR은 CodeRabbit이 자동으로 리뷰합니다(`.coderabbit.yaml`). 초안, 제목에 `WIP`가 있는 PR, Dependabot PR은 리뷰하지 않습니다. 병합을 막지 않는 의견이며, PR 댓글에서 `@coderabbitai`로 질문할 수 있습니다.
- 문서나 저장소 설정만 바꾼 PR과 `master` 푸시는 CI가 빌드와 패키징을 건너뜁니다. PR은 PR의 변경 파일, 푸시는 푸시된 범위 전체(`before..after`)로 판단합니다. 현재 `<Version>`의 태그가 아직 없거나(릴리즈가 될 수 있음) 직전 푸시의 CI가 성공하지 않았으면 푸시는 항상 전부 실행합니다. 범위를 알 수 없을 때(새 브랜치, 강제 푸시, API 오류, 변경 파일 300개 이상)도 전부 실행합니다. 수동 실행도 전부 실행합니다.
- 워크플로의 모든 액션은 전체 커밋 SHA로 고정하고, 뒤에 `# v1.2.3` 형태로 버전을 적습니다. Dependabot이 SHA와 주석을 함께 올립니다. 새 액션을 쓸 때는 태그가 주석 태그면 가리키는 커밋까지 따라가서 커밋 SHA를 적습니다.
- 의존성은 Dependabot이 매주 확인합니다. 패치·마이너 업데이트는 워크플로가 승인하고 검사를 통과하면 자동 병합되며, 메이저 업데이트는 직접 확인합니다.
