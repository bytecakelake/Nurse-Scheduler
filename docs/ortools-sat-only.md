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
| **SAT 전용 `google-ortools-native` 교체 (채택)** | 같은 커밋(v9.15, `551ad10d`)으로 Sat/Util/Init 래퍼만 빌드하고 OR-Tools를 정적으로 링크한다. 관리 DLL과 앱 코드는 바꾸지 않는다. |
| CP-SAT C API(`ortools/sat/c_api`) + Google.Protobuf + `LibraryImport` 직접 바인딩 | NativeAOT에 가장 깔끔하지만 모델 빌더를 다시 작성해야 한다. 장기 후보. |
| NativeAOT 정적 링크(`NativeLibrary` + `DirectPInvoke`) | 채택안 위에 얹는 후속 단계. 단일 실행 파일을 만들 수 있다. |

## 채택안 구성

- `native/ortools-sat/build.sh`
  1. OR-Tools v9.15를 정적 라이브러리로 빌드한다. `USE_SCIP/HIGHS/COINOR/PDLP/GLPK/CPLEX/GUROBI/XPRESS`, `BUILD_MATH_OPT`, `BUILD_FLATZINC`는 끈다. GLOP은 CP-SAT의 LP 완화에 필요하므로 유지한다.
  2. `-ffunction-sections -fdata-sections`로 컴파일하고, 링크할 때 `--gc-sections`를 쓰며 `exports.map`으로 SWIG 진입점만 내보낸다. 쓰지 않는 코드는 링커가 제거한다.
- `NurseScheduler/OrToolsSatOnly.targets`(테스트 프로젝트도 import한다): `-p:OrToolsSatOnly=true`일 때 runtime 패키지 자산을 `ExcludeAssets="all"`로 막고 `NurseScheduler/native/<RID>/google-ortools-native.*`를 출력·게시 폴더에 복사한다. 기본값은 `false`이므로 기존 빌드는 바뀌지 않는다.

```sh
native/ortools-sat/build.sh            # NurseScheduler/native/<RID>/ 에 산출
dotnet test NurseScheduler.slnx -p:OrToolsSatOnly=true
dotnet publish NurseScheduler/NurseScheduler.csproj -c Release -r linux-x64 -p:OrToolsSatOnly=true
```

## 측정 결과 (linux-x64, 2026-12-20)

| 항목 | 공식 패키지 | SAT 전용 |
|---|---|---|
| OR-Tools native 파일 | 102개(라이브러리) / 약 69MB | `google-ortools-native.so` 1개 / 10.7MB |
| 외부 의존성(`DT_NEEDED`) | absl·protobuf·SCIP·HiGHS·COIN-OR 등 | `libc`, `libm`만 |
| NativeAOT publish 폴더(`.dbg` 제외) | 133MB, 파일 103개 | 75MB, 파일 4개 |

관리 DLL이 호출하는 Sat/Util/Init 진입점은 모두 export되어 있다(공식 native와 비교해 빠진 진입점 0개).

## 검증 상태

- [x] 기본 빌드(`OrToolsSatOnly=false`): 기존 테스트 24개 통과, 공식 runtime 자산 사용
- [x] native 파일 없이 `OrToolsSatOnly=true`로 빌드하면 안내 오류 발생
- [x] linux-x64 SAT 전용 native 빌드(의존성 abseil·protobuf·zlib·bzip2를 정적으로 링크)
- [x] `OrToolsSatOnly=true`: 테스트 24개 통과. 테스트 출력에는 SAT 전용 native만 있고 공식 runtime 자산은 없음
- [x] NativeAOT publish(`-r linux-x64`): 같은 ILLink 디스크립터로 만든 AOT 콘솔에서 CP-SAT `Optimal` 응답 확인
- [ ] Windows(MSVC) / macOS / linux-arm64 빌드: CI `ortools-sat` job에서 검증
- [ ] NurseScheduler GUI를 AOT로 실행해 근무표 생성 수동 확인

## CI 구성 (`.github/workflows/release.yml`)

| job | 내용 |
|---|---|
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
