# 설치 시험 도우미. 워크플로 단계에서 `. .github/install-test/lib.ps1`로 불러온다.
$ErrorActionPreference = 'Stop'

$script:InstallRoot = Join-Path $env:LOCALAPPDATA 'NurseScheduler'
$script:DataDir = Join-Path $env:APPDATA 'NurseScheduler'
$script:AppExe = Join-Path $script:InstallRoot 'current\NurseScheduler.exe'
$script:RosterDb = Join-Path $script:DataDir 'roster.db'
$script:CliExe = Join-Path $script:InstallRoot 'current\nurse-scheduler.exe'

function Get-InstalledVersion {
    # Velopack은 현재 버전의 매니페스트를 current\sq.version에 둔다.
    $manifest = Join-Path $script:InstallRoot 'current\sq.version'
    if (-not (Test-Path $manifest)) { return $null }
    if ((Get-Content -Raw $manifest) -match '<version>([^<]+)</version>') { return $Matches[1] }
    throw "sq.version에서 버전을 읽지 못했습니다."
}

function Copy-Logs {
    # 있는 로그만 $Destination으로 모은다. 같은 이름은 덮어쓴다(나중에 부른 쪽이 더 최신이다).
    param([string]$Destination)
    New-Item -ItemType Directory -Force $Destination | Out-Null
    foreach ($f in @(
            (Join-Path $env:RUNNER_TEMP 'setup.log'), (Join-Path $env:RUNNER_TEMP 'uninstall.log'),
            (Join-Path $script:InstallRoot 'Velopack.log'), (Join-Path $script:InstallRoot 'Update.log'))) {
        if (Test-Path $f) { Copy-Item $f $Destination -Force }
    }
    $appLogs = Join-Path $script:DataDir 'logs'
    if (Test-Path $appLogs) {
        New-Item -ItemType Directory -Force (Join-Path $Destination 'app') | Out-Null
        Copy-Item (Join-Path $appLogs '*') (Join-Path $Destination 'app') -Recurse -Force
    }
}

function Get-InstalledVersionOrNull {
    # 대기 반복문용. 설치·업데이트가 파일을 쓰는 중이라 읽기가 일시적으로 실패하면 null로 보고 다시 시도하게 한다.
    try { Get-InstalledVersion } catch { Write-Host "설치된 버전 읽기 일시 오류, 다시 시도: $($_.Exception.Message)"; $null }
}

function Get-AppProcess { Get-Process -Name NurseScheduler -ErrorAction SilentlyContinue }

function Stop-App {
    # 창을 닫아 정상 종료를 시도하고, 안 되면 강제로 끝내며 그 사실을 알린다.
    foreach ($p in @(Get-AppProcess)) {
        [void]$p.CloseMainWindow()
        if (-not $p.WaitForExit(15000)) {
            Write-Host "::warning::앱이 15초 안에 닫히지 않아 강제로 종료합니다(pid $($p.Id))."
            $p.Kill()
            [void]$p.WaitForExit(10000)
        }
    }
}

function Start-App {
    param([string]$UpdateSource)
    if ($UpdateSource) { $env:NURSE_SCHEDULER_UPDATE_SOURCE = $UpdateSource }
    try { Start-Process -FilePath $script:AppExe -PassThru }
    finally { Remove-Item Env:NURSE_SCHEDULER_UPDATE_SOURCE -ErrorAction SilentlyContinue }
}

function Assert-Alive {
    param($Process, [int]$Seconds)
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) {
        $Process.Refresh()
        if ($Process.HasExited) { throw "앱이 ${Seconds}초가 지나기 전에 종료했습니다(종료 코드 $($Process.ExitCode))." }
        Start-Sleep -Milliseconds 500
    }
    $Process.Refresh()
    Write-Host "앱 pid $($Process.Id)이(가) ${Seconds}초 동안 살아 있음(창 핸들 $($Process.MainWindowHandle))"
}

function Wait-Until {
    param([scriptblock]$Condition, [int]$Seconds, [string]$What)
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) {
        $value = & $Condition
        if ($value) { return $value }
        Start-Sleep -Milliseconds 500
    }
    throw "$What : ${Seconds}초 안에 일어나지 않았습니다."
}

function Click-AppButton {
    # 앱의 UI Automation 트리에서 이름이 같은 단추를 찾아 누른다(사용자가 누르는 것과 같은 경로).
    param([int]$ProcessId, [string]$Name, [int]$Seconds = 60)
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $A = [System.Windows.Automation.AutomationElement]
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $ProcessId)),
        (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $Name)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
    $button = Wait-Until -What "단추 '$Name'" -Seconds $Seconds -Condition {
        # 앱이 막 뜨거나 다시 그리는 동안 UI Automation이 일시적으로 예외를 던질 수 있다. 제한 시간까지 다시 시도한다.
        try { $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond) }
        catch { Write-Host "UI Automation 일시 오류, 다시 시도: $($_.Exception.Message)" }
    }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Write-Host "단추 '$Name'을(를) 눌렀습니다."
}

function Install-Silent {
    param([string]$Setup)
    $p = Start-Process -FilePath $Setup -ArgumentList '--silent', '--verbose', '--log', (Join-Path $env:RUNNER_TEMP 'setup.log') -PassThru
    if (-not $p.WaitForExit(300000)) { $p.Kill(); throw 'Setup이 5분 안에 끝나지 않았습니다.' }
    Write-Host "Setup 종료 코드 $($p.ExitCode)"
    if ($p.ExitCode -ne 0) { throw "Setup 종료 코드 $($p.ExitCode)" }
    # Setup은 설치가 끝나면 앱을 실행한다. 이 시험이 앱을 직접 띄우므로 먼저 닫는다.
    Start-Sleep -Seconds 5
    Stop-App
}

function Invoke-Cli {
    # 설치된 명령줄(nurse-scheduler)을 실행해 표준 출력을 줄 배열로 돌려준다. 명령줄은 UTF-8로 출력하므로 그대로 읽는다.
    param([string[]]$Arguments)
    if (-not (Test-Path $script:CliExe)) { throw "$($script:CliExe) 가 없습니다." }
    $previous = [Console]::OutputEncoding
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    try {
        $lines = @(& $script:CliExe @Arguments)
        if ($LASTEXITCODE -ne 0) { throw "nurse-scheduler $($Arguments -join ' ') 종료 코드 $LASTEXITCODE" }
        $lines
    }
    finally { [Console]::OutputEncoding = $previous }
}

function Assert-CliInstalled {
    # 설치 폴더에 명령줄이 있고, 알리는 버전이 설치된 버전과 같으며, 앱이 만든 roster.db의 직원을 같이 본다.
    param([string]$ExpectedVersion, [string]$MarkerName)
    if (-not (Test-Path $script:CliExe)) { throw "설치 폴더에 명령줄이 없습니다: $($script:CliExe)" }
    $version = (Invoke-Cli -Arguments 'version') -join ''
    Write-Host "명령줄 버전: $version"
    if ($version.Trim() -ne "nurse-scheduler $ExpectedVersion") { throw "명령줄 버전 기대 nurse-scheduler $ExpectedVersion / 실제 $version" }
    if ($MarkerName) {
        $staff = Invoke-Cli -Arguments 'staff'
        Write-Host ($staff -join "`n")
        if (-not ($staff | Where-Object { $_ -like "*$MarkerName*" })) { throw "명령줄 staff에 표시용 직원 '$MarkerName'이(가) 보이지 않습니다." }
    }
}
