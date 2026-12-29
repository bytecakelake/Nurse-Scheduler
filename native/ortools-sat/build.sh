#!/usr/bin/env bash
# CP-SAT만 포함한 google-ortools-native 라이브러리를 빌드한다 (Linux / macOS).
#
# 사용법: native/ortools-sat/build.sh [출력 디렉터리]
#   ORTOOLS_REF   : OR-Tools 태그 (기본값은 같은 폴더의 ORTOOLS_VERSION, v9.15 = Google.OrTools 9.15.6755 NuGet과 같은 커밋, 커밋은 ORTOOLS_COMMITS로 확인)
#   WORK_DIR      : 소스·중간 산출물 위치 (기본 native/ortools-sat/.work)
#   JOBS          : 병렬 빌드 수 (기본 CPU 수)
#
# 필요 도구: git, cmake >= 3.24, ninja, C++17 컴파일러, swig 4.x
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ORTOOLS_REF="${ORTOOLS_REF:-$(tr -d '[:space:]' < "${SCRIPT_DIR}/ORTOOLS_VERSION")}"
# 태그→커밋 표(ORTOOLS_COMMITS)에 없는 태그는 빌드하지 않는다.
ORTOOLS_COMMIT="$(awk -v t="${ORTOOLS_REF}" '{sub(/\r$/,"")} $1 == t {print $2}' "${SCRIPT_DIR}/ORTOOLS_COMMITS")"
if [[ ! "${ORTOOLS_COMMIT}" =~ ^[0-9a-f]{40}$ ]]; then
  echo "ORTOOLS_COMMITS에 ${ORTOOLS_REF}의 커밋이 없습니다. 새 태그는 태그→커밋 줄을 먼저 추가하십시오." >&2
  exit 1
fi
WORK_DIR="${WORK_DIR:-${SCRIPT_DIR}/.work}"
JOBS="${JOBS:-$(getconf _NPROCESSORS_ONLN 2>/dev/null || sysctl -n hw.ncpu)}"

case "$(uname -s)-$(uname -m)" in
  Linux-x86_64)  RID=linux-x64 ;;
  Linux-aarch64) RID=linux-arm64 ;;
  Darwin-x86_64) RID=osx-x64 ;;
  Darwin-arm64)  RID=osx-arm64 ;;
  *) echo "지원하지 않는 플랫폼: $(uname -s)-$(uname -m)" >&2; exit 1 ;;
esac
OUT_DIR="${1:-${SCRIPT_DIR}/../../NurseScheduler/native/${RID}}"

SRC="${WORK_DIR}/or-tools"
BUILD_ORTOOLS="${WORK_DIR}/build-ortools-${RID}"
PREFIX="${WORK_DIR}/install-${RID}"
BUILD_NATIVE="${WORK_DIR}/build-native-${RID}"

if [[ ! -d "${SRC}/.git" ]]; then
  git clone --depth 1 --branch "${ORTOOLS_REF}" https://github.com/google/or-tools.git "${SRC}"
fi
actual="$(git -C "${SRC}" rev-parse HEAD)"
if [[ "${actual}" != "${ORTOOLS_COMMIT}" ]]; then
  echo "OR-Tools 커밋 불일치: ${actual} (기대값 ${ORTOOLS_COMMIT})" >&2
  exit 1
fi

# OR-Tools는 BUILD_DEPS로 받은 abseil/protobuf 등을 항상 공유 라이브러리로 빌드한다
# (cmake/dependencies/CMakeLists.txt). 단일 native 파일로 만들기 위해 작업 사본에서만 정적으로 바꾼다.
DEPS_CMAKE="${SRC}/cmake/dependencies/CMakeLists.txt"
git -C "${SRC}" checkout -- cmake/dependencies/CMakeLists.txt
sed -i.bak \
  -e 's/^set(BUILD_SHARED_LIBS ON)$/set(BUILD_SHARED_LIBS OFF)/' \
  -e 's/^  set(protobuf_BUILD_SHARED_LIBS ON)$/  set(protobuf_BUILD_SHARED_LIBS OFF)/' \
  "${DEPS_CMAKE}"
rm -f "${DEPS_CMAKE}.bak"
if grep -qE '^(set\(BUILD_SHARED_LIBS ON\)|  set\(protobuf_BUILD_SHARED_LIBS ON\))$' "${DEPS_CMAKE}"; then
  echo "의존성 정적 빌드 패치 실패: ${DEPS_CMAKE}" >&2
  exit 1
fi

# 1단계: OR-Tools C++ 정적 라이브러리. CP-SAT에 필요 없는 외부 솔버와 부가 모듈은 끈다.
# GLOP은 CP-SAT의 LP 완화에 쓰이므로 유지한다.
SECTION_FLAGS="-ffunction-sections -fdata-sections"
cmake -S "${SRC}" -B "${BUILD_ORTOOLS}" -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_INSTALL_PREFIX="${PREFIX}" \
  -DCMAKE_POSITION_INDEPENDENT_CODE=ON \
  -DCMAKE_C_FLAGS="${SECTION_FLAGS}" \
  -DCMAKE_CXX_FLAGS="${SECTION_FLAGS}" \
  -DBUILD_SHARED_LIBS=OFF \
  -DBUILD_DEPS=ON \
  -DBUILD_CXX=ON \
  -DBUILD_DOTNET=OFF -DBUILD_JAVA=OFF -DBUILD_PYTHON=OFF \
  -DBUILD_SAMPLES=OFF -DBUILD_EXAMPLES=OFF -DBUILD_TESTING=OFF -DBUILD_DOC=OFF \
  -DBUILD_FLATZINC=OFF -DBUILD_MATH_OPT=OFF \
  -DUSE_COINOR=OFF -DUSE_SCIP=OFF -DUSE_HIGHS=OFF -DUSE_PDLP=OFF -DUSE_GLPK=OFF \
  -DUSE_CPLEX=OFF -DUSE_GUROBI=OFF -DUSE_XPRESS=OFF \
  `# bzip2는 기본으로 공유 라이브러리만 만든다. 정적 아카이브(libbz2_static.a)도 만들어 2단계에서 링크한다.` \
  -DENABLE_STATIC_LIB=ON
cmake --build "${BUILD_ORTOOLS}" -j "${JOBS}"
cmake --install "${BUILD_ORTOOLS}"

# 2단계: Sat/Util/Init SWIG 래퍼만 담은 google-ortools-native
cmake -S "${SCRIPT_DIR}" -B "${BUILD_NATIVE}" -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_PREFIX_PATH="${PREFIX}" \
  -DCMAKE_INSTALL_PREFIX="${OUT_DIR}" \
  -DORTOOLS_SOURCE_DIR="${SRC}" \
  -DBZIP2_LIBRARY_RELEASE="${PREFIX}/lib/libbz2_static.a"
cmake --build "${BUILD_NATIVE}" -j "${JOBS}"
cmake --install "${BUILD_NATIVE}" --strip

# 산출물 검증: OR-Tools 의존 라이브러리 없이 시스템 라이브러리만 참조하는지 확인한다.
case "${RID}" in
  linux-*)
    LIB="${OUT_DIR}/google-ortools-native.so"
    exports="$(nm -D --defined-only "${LIB}" | awk '{print $3}')"
    deps="$(readelf -d "${LIB}" | sed -n 's/.*Shared library: \[\(.*\)\]/\1/p')"
    allowed='^(libc\.so\.6|libm\.so\.6|libdl\.so\.2|libpthread\.so\.0|librt\.so\.1|ld-linux-[^ ]+\.so\.[0-9]+)$'
    ;;
  osx-*)
    LIB="${OUT_DIR}/google-ortools-native.dylib"
    exports="$(nm -gU "${LIB}" | awk '{print $3}' | sed 's/^_//')"
    deps="$(otool -L "${LIB}" | tail -n +2 | awk '{print $1}' | grep -v 'google-ortools-native')"
    allowed='^/(usr/lib|System/Library)/'
    ;;
esac
# 관리 어셈블리가 호출하는 세 모듈의 진입점이 export되어 있어야 한다(strip으로 사라지지 않았는지 확인).
for module in Sat Util Init; do
  count="$(printf '%s\n' "${exports}" | grep -c "^CSharp_GooglefOrToolsf${module}_" || true)"
  echo "export ${module}: ${count}"
  if [[ "${count}" -eq 0 ]]; then
    echo "${module} 모듈 진입점이 export되지 않았습니다: ${LIB}" >&2
    exit 1
  fi
done
echo "의존 라이브러리:"; printf '  %s\n' ${deps}
unexpected="$(printf '%s\n' ${deps} | grep -Ev "${allowed}" || true)"
if [[ -n "${unexpected}" ]]; then
  echo "예상하지 못한 의존성: ${unexpected}" >&2
  exit 1
fi

echo "완료: ${OUT_DIR}"
ls -l "${OUT_DIR}"
