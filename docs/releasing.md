# 릴리즈

버전을 정하고 릴리즈를 내는 방법입니다. 사용자용 설치·업데이트 안내는 [README](../README.md#설치)에 있습니다.

## 버전

버전은 `NurseScheduler/NurseScheduler.csproj`의 `<Version>` 하나로 정하고, [SemVer](https://semver.org/lang/ko/)를 따릅니다.

| 바뀐 내용 | 올릴 자리 | 예 |
|---|---|---|
| 기존 데이터나 사용 방식과 호환되지 않음 | 주 버전 | `1.4.2` → `2.0.0` |
| 기능 추가 | 부 버전 | `1.4.2` → `1.5.0` |
| 버그 수정 | 수 버전 | `1.4.2` → `1.4.3` |

꼬리표가 있으면 시험판, 없으면 안정판입니다.

| | 안정판 | 시험판 |
|---|---|---|
| `<Version>` | `1.1.0` | `1.1.0-beta.1`, `1.1.0-beta.2`, … |
| 업데이트 채널 | `<rid>` (예: `win-x64`) | `<rid>-beta` (예: `win-x64-beta`) |
| GitHub 릴리즈 | 일반 릴리즈(Latest) | Pre-release |

앱은 설치할 때 쓴 설치 파일의 채널을 기억하고, 그 채널에서만 업데이트를 받습니다. 안정판 PC는 시험판을 받지 않고, 시험판 PC는 다음 시험판만 받습니다.

릴리즈가 아닌 CI 빌드는 안정판 기준이면 `<Version>-ci.N`, 시험판 기준이면 `<Version>.ci.N`으로 게시합니다. 아티팩트 확인용이고 업데이트 채널에는 올라가지 않습니다.

## 릴리즈 내기

1. `<Version>`을 올려 `master`에 반영합니다.
2. `.github/workflows/release.yml`이 테스트와 6개 RID 패키징을 마친 뒤 `v<Version>` 초안 릴리즈를 만들고, 채널마다 `vpk upload github`으로 파일과 업데이트 목록(`releases.<채널>.json`)을 올린 다음 공개합니다.
3. 버전을 올리지 않은 변경은 릴리즈를 만들지 않고, 배포 파일은 RID별 Actions 아티팩트(`velopack-<rid>`)로만 올라갑니다. 이미 있는 태그(`v<Version>`)로는 다시 릴리즈하지 않습니다.

`release.yml`의 `package` job은 앱을 게시한 뒤 명령줄(`NurseScheduler.Cli`, `nurse-scheduler`)도 같은 RID로 NativeAOT 게시해 실행 파일만 앱의 게시 폴더에 넣고 함께 `vpk pack`합니다. 그래서 설치 파일, Portable zip, 업데이트 패키지에 명령줄이 들어 있고 앱과 같은 채널·버전으로 업데이트됩니다. 파일 이름이 앱의 `--mainExe`와 겹치지 않아야 하며, 만든 실행 파일이 같은 버전을 알리고 데이터베이스를 여는지 `Smoke test CLI` 단계가 확인합니다(osx-x64는 러너와 아키텍처가 달라 건너뜀).

릴리즈 job은 공개하기 전에, 릴리즈에 올라간 설치 파일·Portable zip·업데이트 패키지(nupkg)를 다시 내려받아 빌드 출처 증명(`actions/attest`)을 만듭니다. 이 단계를 하는 `release` job만 `id-token: write`와 `attestations: write`를 갖습니다. 사용자가 확인하는 방법은 [README](../README.md#설치)에 있습니다. `--signer-workflow`를 빼면 이 저장소의 다른 워크플로가 만든 증명도 통과합니다. 증명은 파일의 해시에 묶이므로 이름을 바꿔도 됩니다. 업데이트 목록(`releases.<채널>.json`)은 증명하지 않습니다.

릴리즈 빌드는 같은 채널의 직전 릴리즈를 내려받아, 바뀐 부분만 담은 차분(delta) 패키지를 함께 만듭니다.

릴리즈 노트는 직전 릴리즈 이후의 커밋 제목으로 만들어집니다. 안정판은 직전 안정판부터, 시험판은 직전 릴리즈부터 모읍니다. 사용자에게 보일 설명은 `.github/release-notes/v<버전>.md`에 적어 `<Version>`과 함께 올리면 노트 맨 위에 들어갑니다. 공개되는 즉시 기존 PC에 업데이트가 뜨므로, 데이터와 관련된 경고는 공개 후에 적지 않습니다.

릴리즈 job이 중간에 실패하면 Actions에서 다시 실행합니다. 이미 올라간 채널은 건너뛰고, 끊긴 채널은 지우고 다시 올리며, 다른 커밋을 가리키는 초안은 지우고 다시 만듭니다. 증명 단계가 실패해도 초안이 남으므로 같은 방법으로 다시 실행합니다.

## 시험판에서 안정판으로

1. 새 기능은 시험판(`1.1.0-beta.1`)으로 먼저 냅니다.
2. Actions의 `Install test` 워크플로(`.github/workflows/install-test.yml`)가 통과해야 합니다. 시험 PC에서 직접 확인하지 않습니다. `release.yml`은 릴리즈를 공개하기 전에 이 워크플로를 먼저 돌리고, 실패하면 릴리즈하지 않습니다.
3. 확인이 끝나면 같은 코드에서 꼬리표만 뗀 `1.1.0`으로 안정판을 냅니다.

- 앱은 최근 GitHub 릴리즈 10개 안에서 업데이트를 찾습니다. 안정판 사이의 시험판과 OR-Tools native 릴리즈(`ortools-native-v*`, 업데이트 목록이 없어 건너뜀)는 합쳐 9개 이하로 유지합니다. 넘으면 업데이트가 늦은 안정판 PC가 최신 안정판을 찾지 못합니다.
- 시험판 PC는 안정판을 자동으로 받지 않습니다. 시험이 끝나면 안정판 설치 파일로 다시 설치합니다.

## 설치 시험

`install-test.yml`은 Windows 러너에서 현재 코드를 버전 V와 가짜 다음 버전 V'(같은 코드, 시험용 버전)로 `vpk pack`해 로컬 업데이트 폴더를 만들고 다음을 확인합니다.

- V의 `Setup.exe --silent` 설치, 앱이 20초 동안 살아 있음, `%APPDATA%\NurseScheduler\roster.db`의 표와 기본 팀(1팀, 2팀), 직원 0명
- 직원 한 명을 써 넣고, 앱의 "지금 업데이트"와 "종료하고 업데이트" 단추로 V'로 업데이트(앱의 `UpdateManager` 경로). 설치된 버전이 V'이고 앱이 시작하며 직원이 그대로 있음
- 설치된 명령줄 실행 파일이 있고 V와 V'에서 각각 해당 버전을 표시하며 앱이 쓰는 `roster.db`의 직원 표식을 읽음
- 제거 뒤에도 `roster.db`와 직원이 남음
- 이전 버전의 데이터 폴더(`%LOCALAPPDATA%\NurseScheduler\nurse_scheduler.db`)가 있는 PC에 설치하면 설치는 성공하고 그 폴더는 비워지는 것을 기록함(README의 경고와 같음. 남는지는 검사하지 않음)

앱은 환경 변수 `NURSE_SCHEDULER_UPDATE_SOURCE`에 폴더가 있고, 설치된 버전의 꼬리표에 `install`이 들어 있을 때(`2.0.0-beta.1.install.1`)만 GitHub 대신 그 폴더에서 업데이트를 찾습니다. 실제 릴리즈로 설치한 앱은 변수가 있어도 무시하고 진단 로그에 한 줄을 남깁니다. 이 워크플로만 설정합니다.

한계: V'는 V와 같은 코드로 만들므로, 실제 릴리즈 사이의 데이터베이스 스키마 변경은 이 시험이 아니라 단위 테스트로만 확인합니다.

`pull_request`는 `NurseScheduler.Cli/**`, 패키징, 업데이트, 릴리즈 워크플로, `<Version>` 파일을 바꿀 때만 자동으로 돌고, 그 밖에는 Actions에서 수동으로 실행합니다. **Velopack(`vpk`와 NuGet 패키지)을 올릴 때마다 다시 실행해 통과를 확인합니다.** Setup이 설치 폴더를 다루는 방식과 업데이트 적용은 Velopack 버전에 따라 달라질 수 있기 때문입니다. 로그는 아티팩트(`install-test-logs`, `install-test-legacy-logs`)로 남습니다.

## 핫픽스

`master`에 아직 시험 중인 변경이 있는데 안정판에 급한 수정이 필요하면, 그때만 안정판 태그(예: `v1.1.0`)에서 `hotfix/1.1.1` 브랜치를 만들어 고칩니다. 지금 릴리즈는 `master`에서만 만들어지므로, 이 경우 해당 브랜치에서도 릴리즈하도록 워크플로를 고친 뒤 진행합니다.

## 지켜야 할 값

- `vpk pack`의 `--packId NurseScheduler`는 설치 폴더 이름이 됩니다(Windows: `%LOCALAPPDATA%\NurseScheduler`). 이 폴더는 제거하거나 덮어쓸 때 통째로 지워지므로 앱의 데이터 폴더(`%APPDATA%\NurseScheduler`)와 같게 만들지 않습니다. 바꾸면 이미 설치한 PC는 예전 이름의 폴더에서 계속 업데이트됩니다.
- 채널 꼬리표 `-beta`는 `release.yml`과 앱의 `VelopackAppUpdater.BetaChannelSuffix`가 같아야 합니다.
- `v*` 태그는 저장소 규칙으로 지우거나 옮길 수 없습니다. 앱 업데이트가 태그에 붙은 릴리즈를 기준으로 동작하기 때문입니다.
- `release.yml`의 job 이름이나 RID 목록을 바꾸면 `master` 규칙의 필수 검사 이름도 함께 바꿉니다.
