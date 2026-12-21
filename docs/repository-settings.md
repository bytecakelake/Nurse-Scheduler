# 저장소 설정과 자동화

GitHub 저장소 설정은 코드로 관리되지 않으므로, 현재 적용된 값과 이유를 여기에 기록합니다. 설정을 바꾸면 이 문서도 함께 고칩니다.

## 일반 설정

| 항목 | 값 | 이유 |
|---|---|---|
| 자동 병합 허용(`allow_auto_merge`) | 켬 | Dependabot 패치·마이너 PR을 검사 통과와 승인 후 자동 병합 |
| 병합 후 브랜치 삭제(`delete_branch_on_merge`) | 켬 | 병합된 작업 브랜치가 쌓이지 않게 함 |
| 브랜치 최신화 버튼(`allow_update_branch`) | 켬 | PR 화면에서 `master` 변경을 바로 반영 |
| 병합 방식 | 병합 커밋 | 기존 이력(`Merge pull request #N`)과 같은 방식 유지 |

## `master` 규칙 (Ruleset: `master protection`)

- PR을 거쳐서만 변경합니다. 승인 1명이 필요합니다.
- 필수 상태 검사: `Build and test`, `Package win-x64`, `Package win-arm64`, `Package linux-x64`, `Package linux-arm64`, `Package osx-arm64`, `Package osx-x64`.
  - RID별 패키징 job이 각 플랫폼에서 CP-SAT 전용 native로 테스트를 다시 돌리고 NativeAOT 게시까지 하므로, 이 검사를 모두 통과해야 병합됩니다.
- 강제 푸시와 브랜치 삭제를 막습니다.
- 저장소 관리자의 우회는 `pull_request` 모드로 제한합니다. master에 직접 푸시할 수 없고, PR 병합 화면(또는 `gh pr merge --admin`)에서 우회를 명시적으로 선택해야 승인 없이 병합됩니다. GitHub는 PR 작성자가 자기 PR을 승인하지 못하게 하므로, 1인 저장소에서는 이 우회가 사실상 본인 PR의 병합 경로입니다. 우회하면 승인뿐 아니라 필수 상태 검사도 건너뛰므로, 우회 병합 전에 검사가 모두 통과했는지 직접 확인합니다.

`release.yml`은 모든 PR에서 항상 실행됩니다. `on.paths` 필터를 쓰면 워크플로가 아예 실행되지 않아 필수 상태 검사가 "대기 중"으로 남고 PR이 막히기 때문입니다. 대신 첫 job(`Detect changes`)이 PR의 변경 파일을 확인해, 빌드·테스트·패키지와 무관한 파일만 바뀐 경우 무거운 job을 건너뜁니다.

- 건너뛰는 파일: `docs/`, `.agents/`, `README.md`, `AGENTS.md`, `.coderabbit.yaml`, `.gitignore`, `.github/labeler.yml`, `.github/dependabot.yml`, 라벨러·Dependabot 자동 병합 워크플로. 이 밖의 파일이 하나라도 바뀌면 전부 실행합니다. 이름을 바꾼 파일은 옛 경로도 함께 보며, 변경 파일이 3000개 이상이면(API 목록 한도) 분류하지 않고 전부 실행합니다. `LICENSE`, `NOTICE`, `THIRD_PARTY_NOTICES.md`는 설치 파일에 들어가므로 건너뛰지 않습니다.
- `Build and test`와 OR-Tools native job은 조건으로 건너뜁니다. 조건으로 건너뛴 job은 성공으로 보고되어 필수 상태 검사를 막지 않습니다.
- `Package <rid>`는 matrix job이라 job 단위로 건너뛰면 검사 이름이 RID별로 펼쳐지지 않습니다. 그래서 job은 ubuntu 러너에서 실행하되 모든 단계를 건너뛰어 RID별 검사를 성공으로 보고합니다.
- `master` 푸시와 수동 실행은 릴리즈로 이어질 수 있으므로 항상 전부 실행합니다. 변경 확인 job이 실패하면 건너뛰지 않고 전부 실행합니다.

`release.yml`의 job 이름이나 RID 목록을 바꾸면 필수 상태 검사 이름도 함께 고쳐야 합니다. 그대로 두면 존재하지 않는 검사를 기다리느라 모든 PR이 병합되지 않습니다.

## 보안

- 비밀 정보 검사(secret scanning)와 푸시 보호를 켭니다.
- Dependabot 취약점 알림과 보안 업데이트를 켭니다. 취약한 패키지가 발견되면 주간 일정과 관계없이 PR이 만들어집니다.

## Dependabot

`.github/dependabot.yml`이 매주 월요일 09:00(KST)에 .NET SDK(`global.json`), GitHub Actions, NuGet 패키지를 확인합니다. 제외 대상과 그룹 구성은 파일 안의 주석을 참고하세요.

`.github/workflows/dependabot-auto-merge.yml`이 Dependabot PR을 다음과 같이 처리합니다.

| 업데이트 종류 | 처리 |
|---|---|
| 패치·마이너 | 자동 병합을 켭니다. 필수 상태 검사를 통과하고 저장소 관리자가 승인하면 병합됩니다. 워크플로(`GITHUB_TOKEN`)는 승인할 수 없으므로 승인은 직접 해야 합니다. |
| 메이저 | 자동 병합하지 않고, 직접 확인하라는 댓글을 남깁니다. |

`GITHUB_TOKEN`으로 병합한 커밋은 `master`의 `push` 워크플로를 다시 실행하지 않습니다. 병합 전 PR에서 같은 검사를 모두 통과했으므로 결과는 같습니다. 릴리즈는 `<Version>`을 올린 사람의 PR에서만 만들어지므로 영향이 없습니다.

## 코드 리뷰 (CodeRabbit)

이 저장소의 리뷰는 [CodeRabbit](https://www.coderabbit.ai)이 맡습니다. 설정 파일은 `.coderabbit.yaml`이며, `master`를 대상으로 하는 PR이 열리거나 갱신되면 자동으로 리뷰합니다. 저장소에는 CodeRabbit GitHub 앱이 설치되어 있어야 합니다.

- 한국어로 리뷰하고, 초안(Draft) PR도 리뷰합니다. Dependabot PR과 제목에 `WIP`가 들어간 PR은 건너뜁니다.
- 변경 요청(`request_changes_workflow`)은 끄고 댓글로만 알립니다. CodeRabbit은 필수 상태 검사도, 승인 1명으로 치는 리뷰도 아니므로 병합 조건은 위의 `master` 규칙 그대로입니다.
- 경로별 지침(`path_instructions`)에 `.agents/skills`의 도메인 규칙(하드 제약, Leader의 E 금지, 이월, NativeAOT, Pretendard, 계층 경계)을 옮겨 두었습니다. 요구사항 스킬을 바꾸면 이 지침도 함께 고칩니다.
- 지적은 병합 전에 해결하거나, 적용하지 않는 이유를 댓글로 남깁니다. 질문은 PR 댓글에서 `@coderabbitai`를 불러 합니다.
