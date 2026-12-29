#!/usr/bin/env bash
# 게시된 CP-SAT 전용 OR-Tools native를 내려받아 SHA-256을 확인하고 NurseScheduler/native/<rid>/에 푼다.
# 직접 빌드하지 않는다. 받지 못하거나 체크섬이 다르면 곧바로 실패한다(조용히 다시 빌드하지 않는다).
#
# 사용법: native/ortools-sat/fetch.sh [--verify-only] <rid>... | all
#   버전     : 같은 폴더의 ORTOOLS_VERSION (한 곳에서만 고정)
#   기대 해시: 같은 폴더의 SHA256SUMS (저장소에 커밋. 릴리즈 에셋이 바뀌었는지 이것으로 알아낸다)
#   받는 곳  : GitHub 릴리즈 ortools-native-<버전> (.github/workflows/ortools-native.yml이 게시)
#   OUT_ROOT : 풀 위치 (기본 NurseScheduler/native)
#   REPO     : 받을 저장소 (기본 $GITHUB_REPOSITORY, 없으면 bytecakelake/Nurse-Scheduler)
#   --verify-only: 받아서 해시만 확인하고 풀지 않는다.
# 필요 도구: bash, curl, tar, sha256sum 또는 shasum
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
VERSION="$(tr -d '[:space:]' < "${SCRIPT_DIR}/ORTOOLS_VERSION")"
SUMS="${SCRIPT_DIR}/SHA256SUMS"
OUT_ROOT="${OUT_ROOT:-${SCRIPT_DIR}/../../NurseScheduler/native}"
REPO="${REPO:-${GITHUB_REPOSITORY:-bytecakelake/Nurse-Scheduler}}"
ALL_RIDS=(linux-x64 linux-arm64 osx-arm64 win-x64 win-arm64)

fail() { echo "::error::OR-Tools native ${VERSION}: $*" >&2; exit 1; }

verify_only=false
if [[ "${1:-}" == "--verify-only" ]]; then verify_only=true; shift; fi
[[ $# -ge 1 ]] || fail "사용법: fetch.sh [--verify-only] <rid>... | all"
rids=("$@")
[[ "${rids[0]}" == "all" ]] && rids=("${ALL_RIDS[@]}")

if command -v sha256sum >/dev/null 2>&1; then
  sha256() { sha256sum "$1" | awk '{print $1}'; }
else
  sha256() { shasum -a 256 "$1" | awk '{print $1}'; }
fi

[[ -s "${SUMS}" ]] || fail "native/ortools-sat/SHA256SUMS가 없거나 비어 있습니다. ortools-native 워크플로를 실행해 에셋을 게시한 뒤 그 체크섬을 커밋하십시오."

tmp="$(mktemp -d)"
trap 'rm -rf "${tmp}"' EXIT

for rid in "${rids[@]}"; do
  asset="google-ortools-native-${VERSION}-${rid}.tar.gz"
  expected="$(awk -v a="${asset}" '{sub(/\r$/,"")} $2 == a {print $1}' "${SUMS}")"
  [[ "${expected}" =~ ^[0-9a-f]{64}$ ]] || fail "SHA256SUMS에 ${asset} 줄이 없습니다."
  url="https://github.com/${REPO}/releases/download/ortools-native-${VERSION}/${asset}"
  echo "받는 중: ${url}"
  curl -fsSL --retry 3 --retry-delay 5 -o "${tmp}/${asset}" "${url}" \
    || fail "${asset}을(를) 받지 못했습니다(${url}). 릴리즈 ortools-native-${VERSION}이 게시됐는지 확인하십시오. 자동으로 다시 빌드하지 않습니다."
  actual="$(sha256 "${tmp}/${asset}")"
  [[ "${actual}" == "${expected}" ]] \
    || fail "${asset}의 SHA-256이 저장소에 커밋된 값과 다릅니다(기대 ${expected}, 실제 ${actual}). 릴리즈 에셋이 바뀌었을 수 있습니다."
  echo "확인됨: ${asset} ${actual}"
  if [[ "${verify_only}" != true ]]; then
    dest="${OUT_ROOT}/${rid}"
    rm -rf "${dest}"
    mkdir -p "${dest}"
    # 절대 경로의 'C:' 접두사를 GNU tar가 원격 호스트로 읽지 않도록 풀 폴더로 이동해 푼다.
    ( cd "${dest}" && tar -xzf "${tmp}/${asset}" )
    ls "${dest}"/google-ortools-native.* >/dev/null 2>&1 || fail "${asset}에 google-ortools-native.* 파일이 없습니다."
  fi
done
