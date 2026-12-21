# OR-Tools에서 CP-SAT만 빌드에 포함하기

## 배경

`Google.OrTools` 9.15.6755 NuGet 패키지는 5개 RID의 `Google.OrTools.runtime.*` 패키지를 모두 끌어온다. linux-x64 runtime 패키지 하나에 native 파일 107개, 약 71MB가 들어 있고(osx-arm64 약 57MB, win-x64 약 74MB), 그 안에는 SCIP(13.8MB), HiGHS(5.2MB), COIN-OR(약 9MB), 라우팅·선형 솔버 전체가 포함된 `libortools.so.9`(33MB)가 있다.

NurseScheduler가 쓰는 것은 CP-SAT뿐이다. 관리 어셈블리 `Google.OrTools.dll`의 SWIG P/Invoke 진입점 3,235개 중 앱 경로가 쓰는 모듈은 다음 세 가지다.

| SWIG 모듈 | 진입점 수 |
|---|---|
| `Google.OrTools.Sat` | 41 |
| `Google.OrTools.Util` (`Domain`) | 74 |
| `Google.OrTools.Init` | 27 |

## 검토한 선택지

| 방법 | 판단 |
|---|---|
| 게시 결과에서 SCIP/HiGHS/COIN-OR `.so`만 삭제 | 불가. `libortools.so.9`가 이들을 `DT_NEEDED`로 직접 참조해 로드에 실패한다. |
| CMake 옵션으로 OR-Tools를 다시 빌드하고 공식 .NET 패키지 생성(`BUILD_DOTNET=ON`) | 외부 솔버는 빠지지만 `cmake/dotnet.cmake`가 래퍼 모듈 목록(algorithms, graph, linear_solver, constraint_solver, …)을 고정해 두어 라우팅·선형 솔버 래퍼가 남는다. |
| **SAT 전용 `google-ortools-native` 교체 (채택)** | 같은 커밋(v9.15, `551ad10d`)으로 Sat/Util/Init 래퍼만 빌드한다. OR-Tools C++ 코드와 의존성(abseil, protobuf, zlib, bzip2)을 이 동적 라이브러리 안에 정적으로 링크해 CP-SAT에 필요한 부분만 남긴다. 관리 DLL과 앱 코드는 바꾸지 않는다. |
| CP-SAT C API(`ortools/sat/c_api`) + Google.Protobuf + `LibraryImport` 직접 바인딩 | NativeAOT에 가장 깔끔하지만 모델 빌더를 다시 작성해야 한다. 장기 후보. |
| NativeAOT 정적 링크(`NativeLibrary` + `DirectPInvoke`) | 채택안 위에 얹는 후속 단계. 단일 실행 파일을 만들 수 있다. |

## 채택안 구성

- `native/ortools-sat/build.sh`
  1. OR-Tools v9.15를 정적 라이브러리로 빌드한다. OR-Tools는 의존성을 항상 공유 라이브러리로 빌드하므로, 작업 사본의 `cmake/dependencies/CMakeLists.txt`에서만 `BUILD_SHARED_LIBS`/`protobuf_BUILD_SHARED_LIBS`를 끄고 bzip2 정적 아카이브(`ENABLE_STATIC_LIB`)를 만든다. `USE_SCIP/HIGHS/COINOR/PDLP/GLPK/CPLEX/GUROBI/XPRESS`, `BUILD_MATH_OPT`, `BUILD_FLATZINC`는 끈다. GLOP은 CP-SAT의 LP 완화에 필요하므로 유지한다.
  2. `-ffunction-sections -fdata-sections`로 컴파일하고, 링크할 때 `--gc-sections`를 쓰며 `exports.map`으로 SWIG 진입점만 내보낸다. 쓰지 않는 코드는 링커가 제거한다.
- `NurseScheduler/OrToolsSatOnly.targets`(테스트 프로젝트도 import한다): `-p:OrToolsSatOnly=true`일 때 runtime 패키지 자산을 `ExcludeAssets="all"`로 막고 `NurseScheduler/native/<RID>/google-ortools-native.*`를 출력·게시 폴더에 복사한다. 기본값은 `false`이므로 기존 빌드는 바뀌지 않는다.

```sh
native/ortools-sat/build.sh            # NurseScheduler/native/<RID>/ 에 산출
dotnet test NurseScheduler.slnx -p:OrToolsSatOnly=true
dotnet publish NurseScheduler/NurseScheduler.csproj -c Release -r linux-x64 -p:OrToolsSatOnly=true
```

## 측정 결과 (linux-x64, 2026-12-20)

크기 단위는 MiB이다. NativeAOT 게시 폴더 크기는 `.dbg`(디버그 심볼)를 뺀 값이다.

| 항목 | 공식 패키지 | SAT 전용, 의존성 정적 (채택) | SAT 전용, 의존성 동적 (검토 후 미채택) |
|---|---|---|---|
| `google-ortools-native` | 2.1 (+ `libortools` 31.6) | 10.7 | 8.0 |
| 의존성 라이브러리 | SCIP·HiGHS·COIN-OR·absl·protobuf 등 101개 | 없음(정적 포함) | absl 72개 2.4 + protobuf 4.1 + zlib·bzip2 0.2 = 6.7 |
| OR-Tools 관련 파일 합계 | 102개 / 68.0 | 1개 / 10.7 | 77개 / 14.8 |
| 외부 참조 | 같은 폴더의 의존성 | `libc`, `libm`만 | 같은 폴더의 의존성 + `libc`·`libm`·`libstdc++`·`libgcc_s` |
| NativeAOT 게시 폴더 | 131.8 / 파일 103개 | 74.5 / 파일 4개 | 78.5 / 파일 80개 |

- 의존성을 정적으로 링크하는 구성을 채택했다. 동적 구성은 OR-Tools CMake 패치가 필요 없어 빌드 유지보수가 쉽지만, 파일이 77개로 늘고 크기가 커진다.
- 의존성을 동적으로 바꾸면 OR-Tools 관련 크기가 4.1MiB 늘어난다(10.7 → 14.8). 의존성 라이브러리는 링커가 쓰지 않는 코드를 걷어낼 수 없기 때문이다. 공식 패키지 대비로는 여전히 78% 작다.
- `google-ortools-native` 자체는 10.7 → 8.0MiB로 줄었다. abseil·protobuf 코드와 정적 `libstdc++`가 빠졌기 때문이다.
- RE2는 CP-SAT 경로에서 쓰이지 않아 의존성 목록에 들어가지 않는다.
- 의존성 라이브러리는 strip하지 않은 상태다. `strip --strip-unneeded`를 적용하면 합계가 14.8 → 13.5MiB가 된다(측정만 했고 적용하지 않음).

관리 DLL이 호출하는 Sat/Util/Init 진입점은 두 구성 모두 export된다(41 / 74 / 27개, 공식 native와 비교해 빠진 진입점 0개).

### RID별 CI 산출물 (run 50627548350, 커밋 e45af55)

SAT 전용 native는 CI 산출물에서 압축을 푼 크기이고, 공식 패키지는 `runtimes/<RID>/native` 폴더 전체 크기다. 단위는 MiB이다.

| RID | SAT 전용 `google-ortools-native` | 공식 패키지 native 폴더 |
|---|---|---|
| linux-x64 | 10.6 (`.so`) | 68.0 / 파일 100개 |
| linux-arm64 | 9.6 (`.so`) | 76.1 / 파일 100개 |
| osx-arm64 | 7.3 (`.dylib`) | 54.5 / 파일 100개 |
| win-x64 | 7.5 (`.dll`) | 70.7 / 파일 10개 |
| win-arm64 | 7.4 (`.dll`) | 공식 패키지 없음 |

CI에서 빌드한 linux-x64 파일은 로컬 빌드(10.7)와 크기가 약간 다르다. Ubuntu 22.04 툴체인으로 빌드했기 때문이다.

### 솔버 속도 (linux-x64, 4코어)

같은 모델을 `num_workers:1`, `max_deterministic_time:20`으로 풀어 탐색 경로를 고정하고 벽시계 시간을 비교했다. SAT 전용 native는 26.3–27.4초, 공식 native는 25.3–26.9초가 걸렸다. SAT 전용 빌드가 약 3% 느린데, 컴파일 옵션 차이로 보인다. 같은 OR-Tools 소스이므로 탐색 결과(목적값·하한)는 같다.

## 지원 CPU 기준 (구형 PC)

구형 PC 지원 여부는 CPU가 지원하는 명령어셋으로 판단한다. 지원할 만한지의 근거는 Steam 하드웨어·소프트웨어 설문(2026년 11월, Windows)의 명령어셋 보급률이다.

| 수준 | 필요한 명령어 | Steam Windows 보급률 | 판단 |
|---|---|---|---|
| x86-64-v1 | SSE2, CMPXCHG8B, CMOV | 100.00% (SSE2) | 현재 native 빌드 대상(컴파일러 기본값) |
| x86-64-v2 | + CMPXCHG16B, SSSE3, SSE4.1, SSE4.2, POPCNT | 99.89% (가장 낮은 SSE4.2 기준) | **지원 기준으로 채택** |
| x86-64-v3 | + AVX, AVX2, BMI1, BMI2, FMA, F16C 등 | 97.35% (가장 낮은 BMI2 기준, AVX2 97.39%) | 기준으로 삼지 않음 |
| x86-64-v4 | + AVX-512 | 약 25% | 기준으로 삼지 않음 |

- 기준은 **x86-64-v2**이다. 이를 지원하지 않는 PC는 Steam Windows 기준 0.11%로, 지원 대상에서 제외해도 영향이 거의 없다. .NET 11의 x64 기준선과 Windows 11 24H2의 요구 수준(SSE4.2·POPCNT)과도 일치한다.
- x86-64-v3는 Steam Windows 기준 약 2.6%가 지원하지 않는다. Steam 이용자는 게임용 PC라 평균보다 신형인데도 이 정도다. 병원 사무용 PC에 흔한 저가 CPU(2020~2022년 Pentium Gold·Celeron 등)는 AVX2가 없는 경우가 많아, 실제 사용자 중 미지원 비율은 더 높을 것으로 본다. v3로 빌드하면 이런 PC에서는 앱이 실행 직후 종료된다.
- POPCNT와 MOVBE·LZCNT는 설문 항목에 없다. POPCNT는 SSE4.2와 함께 도입되어 같은 비율로 본다.
- 이 기준은 "이보다 오래된 CPU는 지원하지 않아도 된다"는 하한이다. native 빌드 옵션을 `-march=x86-64-v2`로 올릴지는 속도 이득을 측정한 뒤 정한다. v3 명령어를 쓰고 싶다면 v2·v3 native 두 벌을 배포하고 실행 시 `System.Runtime.Intrinsics.X86.Avx2.IsSupported`로 고르는 방식이 있다. 다만 크기와 CI 빌드 시간이 두 배가 된다.
- ARM64(win-arm64, osx-arm64)는 Windows on ARM 기기와 Apple M 시리즈가 모두 ARMv8 이상이므로 별도 기준을 두지 않는다. Steam 설문은 ARM 명령어셋을 집계하지 않는다.

출처: [Steam Hardware & Software Survey (Windows, 2026년 11월)](https://store.steampowered.com/hwsurvey/?platform=pc)

## 검증 상태

- [x] 기본 빌드(`OrToolsSatOnly=false`): 기존 테스트 24개 통과, 공식 runtime 자산 사용
- [x] native 파일 없이 `OrToolsSatOnly=true`로 빌드하면 안내 오류 발생
- [x] linux-x64 SAT 전용 native 빌드(의존성 정적 구성 채택, 비교용으로 동적 구성도 빌드)
- [x] `OrToolsSatOnly=true`: 두 구성 모두 테스트 24개 통과. 테스트 출력에는 SAT 전용 native와 그 의존성만 있고 공식 runtime 자산은 없음
- [x] NativeAOT publish(`-r linux-x64`): 같은 ILLink 디스크립터로 만든 AOT 콘솔에서 CP-SAT `Optimal` 응답 확인(두 구성 모두)
- [x] Windows(MSVC) x64·ARM64 / macOS arm64 / linux-arm64 빌드: CI `ortools-sat` job 통과, 각 러너에서 `dotnet test -p:OrToolsSatOnly=true` 통과 후 NativeAOT 게시 성공(run 50627548350)
- [ ] NurseScheduler GUI를 AOT로 실행해 근무표 생성 수동 확인

## CI 구성 (`.github/workflows/release.yml`)

| job | 내용 |
|---|---|
| `changes` | PR 변경 파일을 확인해 문서·설정 파일만 바뀌었으면 아래 job의 빌드를 건너뛴다. 자세한 기준은 `docs/repository-settings.md` 참고. |
| `ortools-sat` | RID별(linux-x64, linux-arm64, osx-arm64, win-x64, win-arm64) SAT 전용 native 빌드. 결과를 `actions/cache`에 저장한다. 캐시 키는 `ORTOOLS_TAG` + RID + `native/ortools-sat/**` 해시이므로, OR-Tools 버전이나 빌드 스크립트가 바뀔 때만 다시 빌드한다. |
| `package` | `ortools-sat` 산출물을 내려받아 해당 러너에서 `dotnet test -p:OrToolsSatOnly=true`를 실행한 뒤 `-p:OrToolsSatOnly=true`로 NativeAOT 게시한다. `osx-x64`는 교차 빌드를 지원하지 않아 공식 runtime 패키지를 쓴다. |

- 캐시가 없을 때 처음 빌드하면 오래 걸린다(Linux 4코어 기준 약 1시간, Windows는 더 김). 캐시가 있으면 native 빌드 단계를 건너뛴다.
- Linux는 glibc 호환 범위를 넓히려고 Ubuntu 22.04에서 빌드한다.
- 빌드 스크립트는 산출물을 검증한다: Sat/Util/Init 진입점 export 여부, OR-Tools 외부 라이브러리 의존이 없는지(Linux `readelf`, macOS `otool`, Windows `dumpbin`), Windows는 PE 아키텍처까지 확인한다.
- Windows는 MSVC 동적 런타임(`/MD`)을 쓰므로 VC++ 런타임(`VCRUNTIME140.dll`, `MSVCP140.dll`)이 필요하다. 공식 패키지와 같은 조건이다.
- Windows(`build.ps1`)는 `USE_GUROBI`와 `BUILD_MATH_OPT`를 끄지 않는다. OR-Tools 9.15의 `model_builder_helper.cc`가 옵션과 무관하게 Gurobi 함수를 참조하는데, MSVC에서는 도구 실행 파일이 `/WHOLEARCHIVE`로 라이브러리 전체를 링크해 LNK2019가 난다. `ortools/gurobi`는 `BUILD_MATH_OPT`가 만드는 `math_opt_proto`가 필요하다. 이 코드는 최종 DLL에서 참조되지 않아 제거된다.
- MSVC에서 `ortools::ortools`가 내보내는 `/WHOLEARCHIVE:ortools`는 제거한다. 그대로 두면 라우팅·선형 솔버까지 DLL에 들어간다.

## 남은 결정 사항

- native 바이너리를 저장소에 커밋할지, CI 산출물이나 별도 릴리스로 배포할지
- NativeAOT 정적 링크(`DirectPInvoke`)로 넘어갈지 여부
