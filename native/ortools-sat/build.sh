#!/usr/bin/env bash
# CP-SAT만 포함한 google-ortools-native 라이브러리를 빌드한다 (Linux / macOS).
#
# 사용법: native/ortools-sat/build.sh [출력 디렉터리]
#   ORTOOLS_REF   : OR-Tools 태그 (기본 v9.15 = Google.OrTools 9.15.6755 NuGet과 같은 커밋)
#   WORK_DIR      : 소스·중간 산출물 위치 (기본 native/ortools-sat/.work)
#   JOBS          : 병렬 빌드 수 (기본 CPU 수)
#
# 필요 도구: git, cmake >= 3.24, ninja, C++17 컴파일러, swig 4.x
set -euo pipefail

ORTOOLS_REF="${ORTOOLS_REF:-v9.15}"
ORTOOLS_COMMIT="551ad10d94835c99e5e1e684500d3db398c0e345"  # Google.OrTools.nuspec <repository commit>
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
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
if [[ "${ORTOOLS_REF}" == "v9.15" && "${actual}" != "${ORTOOLS_COMMIT}" ]]; then
  echo "OR-Tools 커밋 불일치: ${actual} (기대값 ${ORTOOLS_COMMIT})" >&2
  exit 1
fi

# 1단계: OR-Tools C++ 정적 라이브러리. CP-SAT에 필요 없는 외부 솔버와 부가 모듈은 끈다.
# GLOP은 CP-SAT의 LP 완화에 쓰이므로 유지한다.
# BUILD_DEPS로 받는 abseil/protobuf/re2/zlib/bzip2는 OR-Tools 기본값대로 공유 라이브러리로 빌드된다.
# 같은 폴더의 서로를 찾도록 RUNPATH를 $ORIGIN(macOS는 @loader_path)으로 설정한다(공식 패키지와 같음).
case "${RID}" in
  osx-*) INSTALL_RPATH='@loader_path' ;;
  *)     INSTALL_RPATH='$ORIGIN' ;;
esac
SECTION_FLAGS="-ffunction-sections -fdata-sections"
cmake -S "${SRC}" -B "${BUILD_ORTOOLS}" -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_INSTALL_PREFIX="${PREFIX}" \
  -DCMAKE_POSITION_INDEPENDENT_CODE=ON \
  -DCMAKE_INSTALL_RPATH="${INSTALL_RPATH}" \
  -DCMAKE_C_FLAGS="${SECTION_FLAGS}" \
  -DCMAKE_CXX_FLAGS="${SECTION_FLAGS}" \
  -DBUILD_SHARED_LIBS=OFF \
  -DBUILD_DEPS=ON \
  -DBUILD_CXX=ON \
  -DBUILD_DOTNET=OFF -DBUILD_JAVA=OFF -DBUILD_PYTHON=OFF \
  -DBUILD_SAMPLES=OFF -DBUILD_EXAMPLES=OFF -DBUILD_TESTING=OFF -DBUILD_DOC=OFF \
  -DBUILD_FLATZINC=OFF -DBUILD_MATH_OPT=OFF \
  -DUSE_COINOR=OFF -DUSE_SCIP=OFF -DUSE_HIGHS=OFF -DUSE_PDLP=OFF -DUSE_GLPK=OFF \
  -DUSE_CPLEX=OFF -DUSE_GUROBI=OFF -DUSE_XPRESS=OFF
cmake --build "${BUILD_ORTOOLS}" -j "${JOBS}"
cmake --install "${BUILD_ORTOOLS}"

# 2단계: Sat/Util/Init SWIG 래퍼만 담은 google-ortools-native와, 그것이 쓰는 의존성 공유 라이브러리
cmake -S "${SCRIPT_DIR}" -B "${BUILD_NATIVE}" -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_PREFIX_PATH="${PREFIX}" \
  -DCMAKE_INSTALL_PREFIX="${OUT_DIR}" \
  -DORTOOLS_SOURCE_DIR="${SRC}"
cmake --build "${BUILD_NATIVE}" -j "${JOBS}"
cmake --install "${BUILD_NATIVE}" --strip

# 산출물 검증
# 1) 관리 어셈블리가 호출하는 세 모듈의 진입점이 export되어 있어야 한다(strip으로 사라지지 않았는지 확인).
# 2) 출력 폴더의 모든 라이브러리는 시스템 라이브러리나 출력 폴더 안의 파일만 참조해야 한다.
case "${RID}" in
  linux-*)
    LIB="${OUT_DIR}/google-ortools-native.so"
    exports="$(nm -D --defined-only "${LIB}" | awk '{print $3}')"
    needed() { readelf -d "$1" | sed -n 's/.*Shared library: \[\(.*\)\]/\1/p'; }
    system_re='^(libc\.so\.6|libm\.so\.6|libdl\.so\.2|libpthread\.so\.0|librt\.so\.1|libstdc\+\+\.so\.6|libgcc_s\.so\.1|ld-linux-[^ ]+\.so\.[0-9]+)$'
    ;;
  osx-*)
    LIB="${OUT_DIR}/google-ortools-native.dylib"
    exports="$(nm -gU "${LIB}" | awk '{print $3}' | sed 's/^_//')"
    needed() { otool -L "$1" | tail -n +2 | awk '{print $1}' | sed 's|^@rpath/||; s|^@loader_path/||'; }
    system_re='^/(usr/lib|System/Library)/'
    ;;
esac
for module in Sat Util Init; do
  count="$(printf '%s\n' "${exports}" | grep -c "^CSharp_GooglefOrToolsf${module}_" || true)"
  echo "export ${module}: ${count}"
  if [[ "${count}" -eq 0 ]]; then
    echo "${module} 모듈 진입점이 export되지 않았습니다: ${LIB}" >&2
    exit 1
  fi
done
missing=0
for f in "${OUT_DIR}"/*; do
  [[ -f "${f}" ]] || continue
  for dep in $(needed "${f}"); do
    [[ "$(basename "${dep}")" == "$(basename "${f}")" ]] && continue
    if [[ "${dep}" =~ ${system_re} || -f "${OUT_DIR}/$(basename "${dep}")" ]]; then continue; fi
    echo "$(basename "${f}") -> ${dep}: 시스템 라이브러리도 아니고 출력 폴더에도 없습니다." >&2
    missing=1
  done
done
[[ "${missing}" -eq 0 ]] || exit 1
echo "포함된 파일:"; ls -l "${OUT_DIR}"
du -sh "${OUT_DIR}"

echo "완료: ${OUT_DIR}"
