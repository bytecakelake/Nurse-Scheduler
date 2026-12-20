# Build the OR-Tools .NET native runtime for win-arm64 from source.
# Google publishes Google.OrTools.runtime.* packages for win-x64, linux-x64,
# linux-arm64, osx-x64 and osx-arm64 only, so win-arm64 is built here.
# The tag must match the Google.OrTools package version in NurseScheduler.csproj
# so the managed SWIG bindings and the native exports agree.
#
# Usage: installer/build-ortools-win-arm64.ps1 -Tag v9.15 -OutDir ortools-native
param(
  [string]$Tag = "v9.15",
  [string]$OutDir = "ortools-native"
)
$ErrorActionPreference = "Stop"
$work = Join-Path $env:RUNNER_TEMP "ortools"
$src = Join-Path $work "src"
$build = Join-Path $work "build"

# Full history (blobs on demand) so OR-Tools derives the same patch number
# as the official package (e.g. 9.15.6755) instead of 9999.
git clone --filter=blob:none --branch $Tag https://github.com/google/or-tools.git $src
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Let CMake pick the installed Visual Studio; -A ARM64 targets native ARM64.
# SCIP uses x86-only inline assembly under MSVC and does not compile for
# ARM64, so the MIP backends SCIP and COIN-OR (CBC/CLP) are left out. The app
# only uses CP-SAT (Google.OrTools.Sat); GLOP, PDLP and HiGHS stay available.
cmake -S $src -B $build -A ARM64 `
  -DBUILD_DEPS=ON -DBUILD_DOTNET=ON -DUSE_SCIP=OFF -DUSE_COINOR=OFF `
  -DBUILD_SAMPLES=OFF -DBUILD_EXAMPLES=OFF -DBUILD_TESTING=OFF
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Only the native library loaded by Google.OrTools.dll (and what it links).
# Two parallel projects: full parallelism exhausted the runner (likely memory)
# (cl D8040 "error creating or communicating with child process").
cmake --build $build --config Release --target google-ortools-native --parallel 2
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force $OutDir | Out-Null
$bin = Join-Path $build "Release\bin"
Copy-Item (Join-Path $bin "*.dll") $OutDir
foreach ($name in "google-ortools-native.dll", "ortools.dll") {
  if (-not (Test-Path (Join-Path $OutDir $name))) {
    $found = Get-ChildItem $build -Recurse -Filter $name |
      Where-Object { $_.FullName -match "\\Release\\" } | Select-Object -First 1
    if (-not $found) { throw "$name was not built" }
    Copy-Item $found.FullName $OutDir
  }
}

# Every DLL must be ARM64 (PE machine 0xAA64), not emulated x64.
$bad = @()
foreach ($dll in Get-ChildItem $OutDir -Filter *.dll) {
  $bytes = [IO.File]::ReadAllBytes($dll.FullName)
  $pe = [BitConverter]::ToInt32($bytes, 0x3C)
  $machine = [BitConverter]::ToUInt16($bytes, $pe + 4)
  "{0,-32} 0x{1:X4}" -f $dll.Name, $machine
  if ($machine -ne 0xAA64) { $bad += $dll.Name }
}
if ($bad) { throw "Not ARM64: $($bad -join ', ')" }
