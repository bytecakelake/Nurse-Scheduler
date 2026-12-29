# CP-SAT만 포함한 google-ortools-native.dll을 빌드한다 (Windows, MSVC).
# build.sh와 같은 2단계 구성이다. 자세한 배경은 docs/development.md의 'OR-Tools native' 참고.
#
# 사용법: native/ortools-sat/build.ps1 [-Arch x64|ARM64] [-OutDir <출력 폴더>]
# 필요 도구: git, cmake >= 3.24, Visual Studio 2022(C++ 워크로드), swig 4.x(PATH)
param(
  [ValidateSet("x64", "ARM64")]
  [string]$Arch = $(if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "ARM64" } else { "x64" }),
  [string]$OutDir = "",
  [string]$Tag = (Get-Content (Join-Path $PSScriptRoot "ORTOOLS_VERSION") -Raw).Trim(),
  [string]$WorkDir = "",
  # Visual Studio 생성기에서 동시에 빌드할 프로젝트 수. 프로젝트마다 cl /MP가 코어를 모두 쓰므로
  # 값을 키우면 메모리가 부족해질 수 있다(windows-11-arm 러너에서 cl D8040 발생 사례).
  [int]$Parallel = 2
)
$ErrorActionPreference = "Stop"

$ScriptDir = $PSScriptRoot
$Rid = if ($Arch -eq "ARM64") { "win-arm64" } else { "win-x64" }
# 태그→커밋 표(ORTOOLS_COMMITS)에 없는 태그는 빌드하지 않는다.
$ExpectedCommit = $null
foreach ($line in Get-Content (Join-Path $ScriptDir "ORTOOLS_COMMITS")) {
  $f = $line.Trim() -split '\s+'
  if ($f.Count -ge 2 -and $f[0] -ceq $Tag) { $ExpectedCommit = $f[1] }
}
if ($ExpectedCommit -notmatch '^[0-9a-f]{40}$') {
  throw "ORTOOLS_COMMITS에 $Tag의 커밋이 없습니다. 새 태그는 태그→커밋 줄을 먼저 추가하십시오."
}
if (-not $WorkDir) { $WorkDir = Join-Path $ScriptDir ".work" }
if (-not $OutDir) { $OutDir = Join-Path $ScriptDir "..\..\NurseScheduler\native\$Rid" }

$Src = Join-Path $WorkDir "or-tools"
$BuildOrTools = Join-Path $WorkDir "build-ortools-$Rid"
$Prefix = Join-Path $WorkDir "install-$Rid"
$BuildNative = Join-Path $WorkDir "build-native-$Rid"

function Invoke-Native {
  param([string]$File, [string[]]$Arguments)
  & $File @Arguments
  if ($LASTEXITCODE -ne 0) { throw "$File 실패 (exit $LASTEXITCODE)" }
}

if (-not (Get-Command swig -ErrorAction SilentlyContinue)) {
  throw "swig를 찾을 수 없습니다. 'choco install swig' 등으로 설치한 뒤 PATH에 추가하십시오."
}

if (-not (Test-Path (Join-Path $Src ".git"))) {
  Invoke-Native git @("clone", "--depth", "1", "--branch", $Tag, "https://github.com/google/or-tools.git", $Src)
}
$actual = (& git -C $Src rev-parse HEAD).Trim()
if ($actual -ne $ExpectedCommit) {
  throw "OR-Tools 커밋 불일치: $actual (기대값 $ExpectedCommit)"
}

# OR-Tools는 BUILD_DEPS 의존성(abseil, protobuf 등)을 항상 공유 라이브러리로 빌드한다.
# 단일 DLL로 만들기 위해 작업 사본에서만 정적으로 바꾼다 (build.sh와 같은 패치).
Invoke-Native git @("-C", $Src, "checkout", "--", "cmake/dependencies/CMakeLists.txt")
$depsCmake = Join-Path $Src "cmake\dependencies\CMakeLists.txt"
$lines = Get-Content $depsCmake
$lines = $lines | ForEach-Object {
  if ($_ -ceq "set(BUILD_SHARED_LIBS ON)") { "set(BUILD_SHARED_LIBS OFF)" }
  elseif ($_ -ceq "  set(protobuf_BUILD_SHARED_LIBS ON)") { "  set(protobuf_BUILD_SHARED_LIBS OFF)" }
  else { $_ }
}
if ($lines -ccontains "set(BUILD_SHARED_LIBS ON)" -or $lines -ccontains "  set(protobuf_BUILD_SHARED_LIBS ON)") {
  throw "의존성 정적 빌드 패치 실패: $depsCmake"
}
Set-Content -Path $depsCmake -Value $lines -Encoding utf8NoBOM

# 1단계: OR-Tools C++ 정적 라이브러리 (외부 LP/MIP 솔버 제외, GLOP은 CP-SAT LP 완화에 필요해 유지)
# MSVC Release(/O2)는 /Gy를 포함하고 링커 /OPT:REF가 참조되지 않는 함수를 제거한다.
Invoke-Native cmake @(
  "-S", $Src, "-B", $BuildOrTools, "-A", $Arch,
  "-DCMAKE_INSTALL_PREFIX=$Prefix",
  "-DCMAKE_POSITION_INDEPENDENT_CODE=ON",
  "-DBUILD_SHARED_LIBS=OFF",
  "-DBUILD_DEPS=ON",
  "-DBUILD_CXX=ON",
  "-DBUILD_DOTNET=OFF", "-DBUILD_JAVA=OFF", "-DBUILD_PYTHON=OFF",
  "-DBUILD_SAMPLES=OFF", "-DBUILD_EXAMPLES=OFF", "-DBUILD_TESTING=OFF", "-DBUILD_DOC=OFF",
  "-DBUILD_FLATZINC=OFF",
  "-DUSE_COINOR=OFF", "-DUSE_SCIP=OFF", "-DUSE_HIGHS=OFF", "-DUSE_PDLP=OFF", "-DUSE_GLPK=OFF",
  "-DUSE_CPLEX=OFF", "-DUSE_XPRESS=OFF",
  # Windows에서는 USE_GUROBI와 BUILD_MATH_OPT를 켠 채로 둔다(OR-Tools 기본값).
  # - model_builder_helper.cc가 USE_GUROBI와 무관하게 Gurobi 함수를 참조하고, MSVC에서는 도구
  #   실행 파일(solve.exe, sat_runner.exe 등)이 /WHOLEARCHIVE로 ortools.lib 전체를 링크하므로
  #   Gurobi를 끄면 LNK2019로 깨진다.
  # - ortools/gurobi는 math_opt_proto가 필요하고, 이 타깃은 BUILD_MATH_OPT=ON일 때만 생긴다.
  # Gurobi는 런타임 동적 로드라 외부 의존성이 없고, 이 코드는 2단계 DLL에서 참조되지 않아 제거된다.
  "-DUSE_GUROBI=ON", "-DBUILD_MATH_OPT=ON",
  # bzip2는 기본으로 공유 라이브러리만 만든다. 정적 아카이브(bz2_static.lib)도 만들어 2단계에서 링크한다.
  "-DENABLE_STATIC_LIB=ON"
)
Invoke-Native cmake @("--build", $BuildOrTools, "--config", "Release", "--parallel", "$Parallel")
Invoke-Native cmake @("--install", $BuildOrTools, "--config", "Release")

# 2단계: Sat/Util/Init SWIG 래퍼만 담은 google-ortools-native.dll
Invoke-Native cmake @(
  "-S", $ScriptDir, "-B", $BuildNative, "-A", $Arch,
  "-DCMAKE_PREFIX_PATH=$Prefix",
  "-DCMAKE_INSTALL_PREFIX=$OutDir",
  "-DORTOOLS_SOURCE_DIR=$Src",
  "-DBZIP2_LIBRARY_RELEASE=$(Join-Path $Prefix 'lib\bz2_static.lib')"
)
Invoke-Native cmake @("--build", $BuildNative, "--config", "Release", "--parallel", "$Parallel")
Invoke-Native cmake @("--install", $BuildNative, "--config", "Release")

# 산출물 검증: 기대한 아키텍처인지, OR-Tools 의존성 DLL 없이 시스템/VC 런타임만 참조하는지 확인한다.
$dll = Join-Path $OutDir "google-ortools-native.dll"
if (-not (Test-Path $dll)) { throw "$dll 이 만들어지지 않았습니다." }
$bytes = [IO.File]::ReadAllBytes($dll)
$pe = [BitConverter]::ToInt32($bytes, 0x3C)
$machine = [BitConverter]::ToUInt16($bytes, $pe + 4)
$expectedMachine = if ($Arch -eq "ARM64") { 0xAA64 } else { 0x8664 }
if ($machine -ne $expectedMachine) {
  throw ("아키텍처 불일치: 0x{0:X4} (기대값 0x{1:X4})" -f $machine, $expectedMachine)
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 Microsoft.VisualStudio.Component.VC.Tools.ARM64 -property installationPath | Select-Object -First 1
if (-not $vsPath) { $vsPath = & $vswhere -latest -products * -property installationPath | Select-Object -First 1 }
$dumpbin = Get-ChildItem (Join-Path $vsPath "VC\Tools\MSVC") -Recurse -Filter dumpbin.exe | Select-Object -First 1
if ($dumpbin) {
  $deps = & $dumpbin.FullName /NOLOGO /DEPENDENTS $dll |
    Where-Object { $_ -match '^\s+\S+\.dll\s*$' } | ForEach-Object { $_.Trim() }
  "의존 DLL:"; $deps | ForEach-Object { "  $_" }
  $allowed = '^(KERNEL32|ADVAPI32|USER32|SHELL32|OLE32|WS2_32|BCRYPT|DBGHELP|SHLWAPI|VCRUNTIME140(_1)?|MSVCP140(_\w+)?|api-ms-win-.*)\.dll$'
  $unexpected = $deps | Where-Object { $_ -notmatch $allowed }
  if ($unexpected) { throw "예상하지 못한 DLL 의존성: $($unexpected -join ', ')" }
} else {
  Write-Warning "dumpbin.exe를 찾지 못해 의존성 검사를 건너뜁니다."
}

"완료: $OutDir"
Get-ChildItem $OutDir
