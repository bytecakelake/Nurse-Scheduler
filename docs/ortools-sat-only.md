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
- `NurseScheduler/OrToolsSatOnly.targets`: `-p:OrToolsSatOnly=true`일 때 runtime 패키지 자산을 `ExcludeAssets="all"`로 막고 `NurseScheduler/native/<RID>/google-ortools-native.*`를 출력·게시 폴더에 복사한다. 기본값은 `false`이므로 기존 빌드는 바뀌지 않는다.

```sh
native/ortools-sat/build.sh            # NurseScheduler/native/<RID>/ 에 산출
dotnet test NurseScheduler.slnx -p:OrToolsSatOnly=true
dotnet publish NurseScheduler/NurseScheduler.csproj -c Release -r linux-x64 -p:OrToolsSatOnly=true
```

## 검증 상태

- [x] 기본 빌드(`OrToolsSatOnly=false`): 기존 테스트 24개 통과
- [x] native 파일 없이 `OrToolsSatOnly=true`로 빌드하면 안내 오류 발생
- [ ] linux-x64 SAT 전용 native 빌드 완료와 크기 측정
- [ ] 필요한 진입점 142개 export 확인
- [ ] `OrToolsSatOnly=true`로 테스트 24개 통과
- [ ] NativeAOT publish 확인
- [ ] Windows(MSVC) / macOS 빌드

## 남은 결정 사항

- native 바이너리를 저장소에 커밋할지, CI 산출물이나 별도 릴리스로 배포할지
- Windows 빌드 스크립트(PowerShell) 추가 여부
- NativeAOT 정적 링크(`DirectPInvoke`)로 넘어갈지 여부
