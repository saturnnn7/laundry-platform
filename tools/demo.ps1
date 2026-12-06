<#
Runs the whole demo: simulator -> broker -> Host -> REST API. Run it from any folder:
  .\tools\demo.ps1
  .\tools\demo.ps1 -CheckOnly      only the prerequisite checks, nothing is started
  .\tools\demo.ps1 -Until 4        run steps 1 to 4, then clean up and print the summary
Exit code: 0 every step that ran was OK, 1 a check or a step failed, or a wrong argument.
Works in Windows PowerShell 5.1 and in PowerShell 7.
#>
[CmdletBinding()]
param(
    [int]$TimeLimitSeconds = 300,
    [switch]$CheckOnly,
    [int]$Until = 10          # the last step to run, 2 to 10
)

if ($Until -lt 2 -or $Until -gt 10) {
    Write-Host "-Until must be a number from 2 to 10, not $Until."
    exit 1
}

# Native tools print to stderr as part of normal work, so errors are checked by hand.
$ErrorActionPreference = 'Continue'

# ---- constants
$RepoRoot    = Split-Path -Parent $PSScriptRoot
$Backend     = Join-Path $RepoRoot 'src/backend'
$SimDir      = Join-Path $RepoRoot 'src/simulator'
$CertDir     = Join-Path $RepoRoot 'certs'
$ComposeFile = Join-Path $RepoRoot 'infra/compose/compose.yaml'
$LocationId  = '0f1e2d3c-4b5a-4968-8777-665544332211'   # the id the Development seed uses
$Port        = 5080
$Base        = "http://localhost:$Port/api/v1"
$Devices     = @('sim-0001', 'sim-0002')
$PollSeconds = 2
$HumanWaitSeconds = 120                                  # time the human gets to press Ctrl+C
$BuildLimitSeconds = 180                                  # limit for building the Host
$ReadyLimitSeconds = 60                                   # limit for the Host to answer Healthy after it starts
$EarlyCloseSeconds = 5                                   # a Host window that ends within this time is reported at once
$script:Results = New-Object System.Collections.ArrayList
$script:Procs = @{}
$script:StartedCompose = $false
$script:Auth = $null
$script:Waited = 0
$script:LogDir = $null
$script:LogFile = $null
$script:HostReady = $false
$script:SimRuns = 0

# ---- helpers

# Runs a native command quietly and returns its exit code.
function Invoke-Quiet([string]$File, [string[]]$Arguments) {
    & $File @Arguments *> $null
    return $LASTEXITCODE
}

# Waits until the condition is true or the time is over. Sets $script:Waited to the seconds spent.
function Wait-Until([scriptblock]$Condition, [int]$TimeoutSec, [int]$IntervalSec = 1) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        $ok = $false
        try { $ok = [bool](& $Condition) } catch { $ok = $false }
        if ($ok) { $script:Waited = [int][math]::Round($watch.Elapsed.TotalSeconds); return $true }
        Start-Sleep -Seconds $IntervalSec
    } while ($watch.Elapsed.TotalSeconds -lt $TimeoutSec)
    $script:Waited = [int][math]::Round($watch.Elapsed.TotalSeconds)
    return $false
}

# One HTTP call. Returns the parsed body; a failure throws.
function Invoke-Api([string]$Method, [string]$Path, $Body = $null) {
    $args2 = @{ Uri = "$Base$Path"; Method = $Method; ContentType = 'application/json'; UseBasicParsing = $true }
    if ($Body) { $args2.Body = ($Body | ConvertTo-Json) }
    if ($script:Auth) { $args2.Headers = $script:Auth }
    return Invoke-RestMethod @args2
}

# The machines of the demo location.
function Get-Machines { return @((Invoke-Api 'GET' "/locations/$LocationId/machines").items) }

# The machines of the two demo devices, ordered by device id.
function Get-DemoMachines { return @(Get-Machines | Where-Object { $Devices -contains $_.deviceId } | Sort-Object deviceId) }

function Test-BothOffline { $m = Get-DemoMachines; return ($m.Count -eq 2) -and (@($m | Where-Object { $_.online }).Count -eq 0) }

function Test-BothIdleOnline {
    $m = Get-DemoMachines
    return ($m.Count -eq 2) -and (@($m | Where-Object { $_.online -and $_.cycleState -eq 'idle' }).Count -eq 2)
}

function Get-FreshSeed {
    do { $seed = Get-Random -Minimum 1000 -Maximum 2000000000 } while ($script:UsedSeeds -contains $seed)
    $script:UsedSeeds += $seed
    return $seed
}
$script:UsedSeeds = @()

# Starts the simulator in its own console window, through a launcher file in the log folder.
# The window title says which window takes the Ctrl+C of step 7.
function Start-Simulator([string]$Name, [int]$Count) {
    $script:SimRuns++
    $run = $script:SimRuns
    $seed = Get-FreshSeed
    $title = if ($Name -eq 'sim1') { "DEMO simulator (run $run) - Ctrl+C here in step 7" } else { "DEMO simulator (run $run) - the script stops it" }
    Write-Host "    simulator run ${run}: $Count devices, seed $seed, window title: $title"
    $launcher = @'
$Host.UI.RawUI.WindowTitle = '__TITLE__'
Set-Location -LiteralPath '__SIMDIR__'
$arguments = 'run laundry-sim run wash-cycle --devices __COUNT__ --speed 5 --seed __SEED__ --location-id __LOCATION__ --cert-dir "__CERTS__"'
# Same console, so Ctrl+C reaches uv and python. The window stays until uv has ended and had time to stop cleanly.
$child = Start-Process -FilePath 'uv' -ArgumentList $arguments -NoNewWindow -PassThru
$null = $child.Handle   # keeps the exit code readable after the process ends
try { $child.WaitForExit() }
finally {
    $child.WaitForExit()
    exit $child.ExitCode
}
'@
    $launcher = $launcher.Replace('__TITLE__', (Format-Quoted $title)).Replace('__SIMDIR__', (Format-Quoted $SimDir))
    $launcher = $launcher.Replace('__COUNT__', "$Count").Replace('__SEED__', "$seed").Replace('__LOCATION__', $LocationId).Replace('__CERTS__', (Format-Quoted $CertDir))
    $launcherFile = Write-Launcher "sim-run-$run.ps1" $launcher
    $script:Procs[$Name] = Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-File', "`"$launcherFile`"") -PassThru
}

# Ends a process and all its children.
function Stop-Tree($Process) {
    if ($Process -and -not $Process.HasExited) { & taskkill /PID $Process.Id /T /F *> $null }
}

# Reads all lines of a log that a launcher may still be writing. The file is opened so that a writer
# is allowed, so no lock is hit. A missing or unreadable file gives no lines and no error.
function Read-LogLines([string]$Path) {
    if (-not $Path) { return @() }
    $lines = New-Object System.Collections.ArrayList
    $stream = $null
    try {
        $stream = [System.IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
        $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8)
        while ($null -ne ($line = $reader.ReadLine())) { [void]$lines.Add($line) }
    }
    catch { return @() }
    finally { if ($stream) { $stream.Dispose() } }
    return @($lines)
}

function Get-HostLogLines { return @(Read-LogLines $script:LogFile) }

# ---- steps

# 1. Checks only; nothing is changed. Returns $true when everything is in place.
function Test-Prerequisites {
    $problems = New-Object System.Collections.ArrayList
    Push-Location $Backend
    try { $sdk = & dotnet --version 2>$null } finally { Pop-Location }
    if (-not ($sdk -and "$sdk".StartsWith('10.'))) { [void]$problems.Add('dotnet SDK 10.x not found. Install the .NET 10 SDK.') }
    if ((Invoke-Quiet 'docker' @('info')) -ne 0) { [void]$problems.Add('docker server not reachable. Start Docker Desktop.') }
    elseif ((Invoke-Quiet 'docker' @('compose', 'version')) -ne 0) { [void]$problems.Add('docker compose not found. Install Docker Compose v2.') }
    if ((Invoke-Quiet 'uv' @('--version')) -ne 0) { [void]$problems.Add('uv not found. Install uv from https://docs.astral.sh/uv/.') }
    foreach ($key in @('Jwt:SigningKey', 'ConnectionStrings:Postgres')) {
        if (-not (Test-Setting $key)) { [void]$problems.Add("$key is not set. Set the environment variable $($key.Replace(':', '__')) or the user secret of src/Host (see src/backend/README.md).") }
    }
    $files = @('ca.crt', 'mosquitto.crt', 'mosquitto.key', 'backend.crt', 'backend.key')
    foreach ($n in 1..5) { $files += ('sim-{0:D4}.crt' -f $n); $files += ('sim-{0:D4}.key' -f $n) }
    $missing = @($files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $CertDir $_)) })
    if ($missing.Count -gt 0) { [void]$problems.Add('certificates missing in certs/ (' + ($missing -join ', ') + '). run: .\tools\gen-certs.ps1 -Devices 5') }
    if (Test-PortInUse) { [void]$problems.Add("port $Port is in use. Stop the program that uses it.") }
    foreach ($p in $problems) { Write-Host "    MISSING: $p" }
    if ($problems.Count -eq 0) { Write-Host '    all prerequisites are in place' }
    return ($problems.Count -eq 0)
}

# True when a setting exists as an environment variable or a user secret. The value is never read out.
function Test-Setting([string]$Key) {
    if (Get-Item -Path ('Env:' + $Key.Replace(':', '__')) -ErrorAction SilentlyContinue) { return $true }
    Push-Location $Backend
    try { $secrets = @(& dotnet user-secrets list --project src/Host 2>$null) } finally { Pop-Location }
    return (@($secrets | Where-Object { $_ -match ('^' + [regex]::Escape($Key) + '\s*=') }).Count -gt 0)
}

function Test-PortInUse {
    $client = New-Object System.Net.Sockets.TcpClient
    try { $client.Connect('127.0.0.1', $Port); return $true } catch { return $false } finally { $client.Close() }
}

# 2. Starts the broker and PostgreSQL. Stops them at the end only if this script started them.
function Start-Compose {
    $running = @(& docker compose -f $ComposeFile ps --status running --services 2>$null)
    if ($running -contains 'postgres' -and $running -contains 'mosquitto') {
        Write-Host '    the containers were already running; they stay running at the end'
        return $true
    }
    $script:StartedCompose = $true
    & docker compose -f $ComposeFile up -d --wait *> $null
    if ($LASTEXITCODE -ne 0) { Write-Host '    docker compose up failed'; return $false }
    Write-Host '    the broker and PostgreSQL are healthy; the script stops them at the end'
    return $true
}

# A single quote in a path is doubled, because the launchers hold the paths in single quotes.
function Format-Quoted([string]$Text) { return $Text.Replace("'", "''") }

# Writes a launcher script into the log folder and returns its path. The file is UTF-8 with a byte
# order mark, so Windows PowerShell 5.1 reads non-ASCII letters in a path right, and has LF endings.
function Write-Launcher([string]$FileName, [string]$Text) {
    $path = Join-Path $script:LogDir $FileName
    [System.IO.File]::WriteAllText($path, $Text.Replace("`r`n", "`n"), (New-Object System.Text.UTF8Encoding($true)))
    return $path
}

# 3. Builds the Host, then starts it in its own window; its output also goes to a log file.
# The build has its own limit, so the readiness limit covers only the start.
# A small launcher script is started with -File, so no long command line has to be quoted.
function Start-HostApp {
    $script:LogDir = Join-Path ([System.IO.Path]::GetTempPath()) ('laundry-demo-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $script:LogDir | Out-Null
    $script:LogFile = Join-Path $script:LogDir 'host.log'
    Write-Host "    log folder: $script:LogDir"
    if (-not (Build-Host)) { return $false }

    $launcher = @'
$Host.UI.RawUI.WindowTitle = 'DEMO Host - Ctrl+C here only in step 10'
Set-Location -LiteralPath '__BACKEND__'
Add-Content -LiteralPath '__LOG__' -Value 'host window started'
$code = $null
try {
    dotnet run --project src/Host --no-build --launch-profile http 2>&1 | ForEach-Object { $_; Add-Content -LiteralPath '__LOG__' -Value ([string]$_) }
    $code = $LASTEXITCODE
}
finally {
    # After Ctrl+C the pipeline stops at once, but the Host needs a moment to stop. The window stays until it has ended.
    $until = (Get-Date).AddSeconds(20)
    while ((Get-Process -Name 'Laundry.Host' -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $until)) { Start-Sleep -Milliseconds 200 }
    $note = 'host process ended'
    if ($null -ne $code) { $note = $note + ', exit code ' + $code }
    Add-Content -LiteralPath '__LOG__' -Value $note
}
exit $code
'@
    $launcher = $launcher.Replace('__BACKEND__', (Format-Quoted $Backend)).Replace('__LOG__', (Format-Quoted $script:LogFile))
    $launcherFile = Write-Launcher 'host-run.ps1' $launcher

    $script:Procs['host'] = Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-File', "`"$launcherFile`"") -PassThru
    if (Test-HostClosedEarly) { return $false }
    $script:HostReady = $false
    [void](Wait-Until { Test-HostReady } $ReadyLimitSeconds)
    if (-not $script:HostReady) { Show-HostFailure; return $false }
    Write-Host "    ready after $script:Waited s"
    return $true
}

# True, with a message, when the Host window ended within the first seconds.
function Test-HostClosedEarly {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $EarlyCloseSeconds) {
        if ($script:Procs['host'].HasExited) {
            Write-Host "    the Host window closed within $([int][math]::Ceiling($watch.Elapsed.TotalSeconds)) s"
            Show-HostFailure
            return $true
        }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

# True when /health/ready says Healthy, or when the Host process has ended (nothing more to wait for).
function Test-HostReady {
    if ($script:Procs['host'].HasExited) { return $true }
    $script:HostReady = ((Invoke-WebRequest -Uri "http://localhost:$Port/health/ready" -UseBasicParsing).Content -eq 'Healthy')
    return $script:HostReady
}

# Builds the Host project with a time limit. The output goes to build.log in the log folder.
function Build-Host {
    $buildLog = Join-Path $script:LogDir 'build.log'
    $buildErr = Join-Path $script:LogDir 'build-errors.log'
    Write-Host "    building the Host (limit $BuildLimitSeconds s)"
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $build = Start-Process -FilePath 'dotnet' -ArgumentList @('build', 'src/Host', '--nologo', '-v', 'minimal') -WorkingDirectory $Backend -NoNewWindow -PassThru -RedirectStandardOutput $buildLog -RedirectStandardError $buildErr
    $null = $build.Handle   # keeps the exit code readable after the process ends
    if (-not $build.WaitForExit($BuildLimitSeconds * 1000)) {
        Stop-Tree $build
        Write-Host "    the build did not finish in $BuildLimitSeconds s. Last lines of build.log:"
        Show-LastLines $buildLog 20
        return $false
    }
    if ($build.ExitCode -ne 0) {
        Write-Host "    the build failed (exit code $($build.ExitCode)). Last lines of build.log:"
        Show-LastLines $buildLog 20
        return $false
    }
    Write-Host "    built in $([int]$watch.Elapsed.TotalSeconds) s"
    return $true
}

# Says what became of the Host and shows the end of its log.
function Show-HostFailure {
    $p = $script:Procs['host']
    if ($p.HasExited) { Write-Host "    the Host ended with exit code $($p.ExitCode)" }
    else { Write-Host "    the Host is still running but /health/ready did not answer Healthy in $ReadyLimitSeconds s" }
    if (-not (Test-Path -LiteralPath $script:LogFile)) { Write-Host '    host.log does not exist: the launcher did not run. Try: powershell -NoProfile -File host-run.ps1 in the log folder, and check Get-ExecutionPolicy -List' }
    elseif (@(Get-HostLogLines).Count -eq 0) { Write-Host '    the log is empty: look at the Host window for the reason' }
    else { Write-Host '    last 20 lines of host.log:'; Show-LastLines $script:LogFile 20 }
}

function Show-LastLines([string]$Path, [int]$Count) {
    @(Read-LogLines $Path) | Select-Object -Last $Count | ForEach-Object { Write-Host "      $_" }
}

# 4. A new account on every run, with a password made at run time. Nothing secret is printed.
function Connect-Demo {
    $email = 'demo-' + [guid]::NewGuid().ToString('N').Substring(0, 8) + '@example.com'
    $password = 'Pw-' + [guid]::NewGuid().ToString('N')
    $body = @{ email = $email; password = $password }
    [void](Invoke-Api 'POST' '/auth/register' $body)
    $token = (Invoke-Api 'POST' '/auth/login' $body).accessToken
    $script:Auth = @{ Authorization = "Bearer $token" }
    Write-Host "    registered and logged in as $email"
    return $true
}

# 6. Print every change of a machine until the cycles are over or the time limit ends.
function Watch-Cycle {
    $last = @{}
    $seenRunning = @{}
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeLimitSeconds) {
        foreach ($m in (Get-DemoMachines)) {
            $line = "online=$($m.online) phase=$($m.cycleState)"
            if ($last[$m.deviceId] -ne $line) {
                Write-Host ("    {0} {1} {2}" -f (Get-Date -Format 'HH:mm:ss'), $m.deviceId, $line)
                $last[$m.deviceId] = $line
            }
            if ($m.cycleState -eq 'running') { $seenRunning[$m.deviceId] = $true }
        }
        $done = ($seenRunning.Count -eq $Devices.Count) -and (@(Get-DemoMachines | Where-Object { $_.cycleState -eq 'running' }).Count -eq 0)
        if ($done) { Write-Host '    both cycles have finished'; return $true }
        Start-Sleep -Seconds $PollSeconds
    }
    Write-Host "    the time limit of $TimeLimitSeconds s ended the watch"
    return $false
}

# True while the Host process of the demo is running.
function Test-HostAlive { return ($script:Procs['host'] -and -not $script:Procs['host'].HasExited) }

# Says what became of the Host process and shows the last log lines. The line "Application is
# shutting down" in them means the Host was asked to stop (Ctrl+C or a signal).
function Show-HostState([int]$Count = 15) {
    $p = $script:Procs['host']
    if (Test-HostAlive) { Write-Host '    the Host process is still running'; return }
    Write-Host "    the Host process has ended, exit code $($p.ExitCode)"
    $lines = @(Get-HostLogLines | Select-Object -Last $Count)
    $shutdown = @($lines | Where-Object { $_ -match 'Application is shutting down' }).Count -gt 0
    Write-Host "    the line 'Application is shutting down' is $(if ($shutdown) { 'among' } else { 'not among' }) the last $Count log lines:"
    $lines | ForEach-Object { Write-Host "      $_" }
}

# Why the devices did not go offline: the state of the Host, of the API and of the two machines.
function Show-OfflineDiagnosis {
    Show-HostState
    try {
        Write-Host '    the API answers; last known state of the two machines:'
        foreach ($m in (Get-DemoMachines)) { Write-Host "      $($m.deviceId) online=$($m.online) phase=$($m.cycleState)" }
    }
    catch { Write-Host "    the API does not answer: $($_.Exception.Message)" }
}

# 7. The human stops the simulator with Ctrl+C; the devices must go offline at once.
function Test-CleanStop {
    if (-not (Test-HostAlive)) { Write-Host '    the Host process is not running before the prompt'; Show-HostState; return $false }
    Write-Host '    >>> Press Ctrl+C now in the window titled "DEMO simulator (run 1)" and in no other window <<<'
    [void](Wait-Until { $script:Procs['sim1'].HasExited -or -not (Test-HostAlive) } $HumanWaitSeconds)
    if (-not (Test-HostAlive)) {
        Write-Host '    the Host window ended while waiting for Ctrl+C in the simulator window'
        Show-HostState
        return $false
    }
    if (-not $script:Procs['sim1'].HasExited) { Write-Host '    the simulator window was not closed in time'; return $false }
    if (-not (Wait-Until { Test-BothOffline } 30)) {
        Write-Host "    the devices were not both offline after $script:Waited s"
        Show-OfflineDiagnosis
        return $false
    }
    Write-Host "    both devices offline after $script:Waited s; the simulator window ended by itself"
    return $true
}

# 8. Kill the whole simulator while idle: only the last will can make the devices offline quickly.
function Test-KillCase {
    Start-Simulator 'sim2' 2
    if (-not (Wait-Until { Test-BothIdleOnline } 60)) {
        Write-Host '    the devices did not come online and idle in 60 s'
        Show-OfflineDiagnosis
        return $false
    }
    Write-Host '    killing the whole simulator process tree now (no clean stop)'
    Stop-Tree $script:Procs['sim2']
    if (-not (Wait-Until { Test-BothOffline } 30)) {
        Write-Host "    the devices were not both offline after $script:Waited s"
        Show-OfflineDiagnosis
        return $false
    }
    Write-Host "    both devices offline after $script:Waited s"
    Write-Host '    the machines were idle, so the 180 s silence rule cannot explain this: it is the last will'
    return $true
}

# 9. A device the seed does not know (sim-0005) must change nothing.
function Test-UnknownDevice {
    $before = (Get-Machines | ForEach-Object { $_.deviceId } | Sort-Object) -join ' '
    Write-Host "    before: $(@(Get-Machines).Count) machines: $before"
    Start-Simulator 'sim3' 5
    Start-Sleep -Seconds 15
    Stop-Tree $script:Procs['sim3']
    $after = (Get-Machines | ForEach-Object { $_.deviceId } | Sort-Object) -join ' '
    Write-Host "    after:  $(@(Get-Machines).Count) machines: $after"
    foreach ($line in (Get-HostLogLines | Where-Object { $_ -match 'sim-0005' } | Select-Object -First 3)) {
        Write-Host ('    log: ' + ($line.Substring(0, [math]::Min(160, $line.Length))))
    }
    if (($before -ne $after) -or ($after -match 'sim-0005')) { Write-Host '    the machine list changed, or sim-0005 appeared'; return $false }
    Write-Host '    the machine list did not change and sim-0005 did not appear'
    return $true
}

# 10. The human stops the Host with Ctrl+C; it must end by itself.
function Test-HostStop {
    if (-not (Test-HostAlive)) { Write-Host '    the Host process is not running before the prompt'; Show-HostState; return $false }
    Write-Host '    >>> Press Ctrl+C now in the window titled "DEMO Host" and in no other window <<<'
    $pressed = Wait-Until { $script:Procs['host'].HasExited -or (@(Get-HostLogLines | Where-Object { $_ -match 'Application is shutting down' }).Count -gt 0) } $HumanWaitSeconds
    if (-not $pressed) { Write-Host '    no shutdown was seen in time'; return $false }
    if (-not (Wait-Until { $script:Procs['host'].HasExited -and -not (Get-Process -Name 'Laundry.Host' -ErrorAction SilentlyContinue) } 20)) {
        Write-Host '    the Host process did not end within 20 s after the shutdown began'
        Show-HostState
        return $false
    }
    Write-Host "    the Host process ended by itself, $script:Waited s after the shutdown began"
    return $true
}

# ---- run steps in order, with a step that stops the demo when it fails

function Invoke-Step([int]$Number, [string]$Title, [string]$Proves, [scriptblock]$Body) {
    Write-Host ''
    Write-Host "[$Number] $Title"
    Write-Host "    proves: $Proves"
    $ok = $false
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    try { $out = @(& $Body); $ok = ($out.Count -gt 0) -and ($out[-1] -eq $true) } catch { Write-Host "    error: $($_.Exception.Message)" }
    Write-Host "    step $Number took $([int]$watch.Elapsed.TotalSeconds) s"
    [void]$script:Results.Add([pscustomobject]@{ N = $Number; Title = $Title; Ok = $ok })
    if (-not $ok) { throw "step $Number failed" }
}

# Stops everything the script started, then reports.
function Stop-Everything {
    Write-Host ''
    Write-Host 'Cleanup'
    foreach ($name in @($script:Procs.Keys)) {
        $p = $script:Procs[$name]
        if ($p -and -not $p.HasExited) { Stop-Tree $p; Write-Host "    stopped $name" }
    }
    if ($script:StartedCompose) { & docker compose -f $ComposeFile stop *> $null; Write-Host '    stopped the compose containers (stop, not down)' }
    Start-Sleep -Seconds 1
    $left = @($script:Procs.Values | Where-Object { -not $_.HasExited }).Count
    Write-Host "    processes of the script still running: $left"
}

$exitCode = 1
Write-Host '[1] Prerequisites'
Write-Host '    proves: every tool, key, certificate and port the demo needs is in place'
$ready = Test-Prerequisites
if ($CheckOnly -or -not $ready) {
    exit $(if ($ready) { 0 } else { 1 })
}
[void]$script:Results.Add([pscustomobject]@{ N = 1; Title = 'Prerequisites'; Ok = $true })

try {
    $steps = @(
        @{ N = 2; Title = 'Compose'; Proves = 'the broker and the database are up and healthy'; Body = { Start-Compose } },
        @{ N = 3; Title = 'Host'; Proves = 'the Host builds, starts, migrates and answers /health/ready'; Body = { Start-HostApp } },
        @{ N = 4; Title = 'Demo account'; Proves = 'register and login work, the token opens the machine routes'; Body = { Connect-Demo } },
        @{ N = 5; Title = 'Simulator, run 1'; Proves = 'two simulated devices connect to the broker with their own certificates'; Body = { Start-Simulator 'sim1' 2; $true } },
        @{ N = 6; Title = 'Watch'; Proves = 'readings travel simulator -> broker -> Host -> API, a cycle runs and ends'; Body = { Watch-Cycle } },
        @{ N = 7; Title = 'Clean stop'; Proves = 'a clean stop of the simulator makes the devices offline at once'; Body = { Test-CleanStop } },
        @{ N = 8; Title = 'Kill case'; Proves = 'a killed simulator is noticed through the last will'; Body = { Test-KillCase } },
        @{ N = 9; Title = 'Unseeded device'; Proves = 'a device the Host does not know creates nothing'; Body = { Test-UnknownDevice } },
        @{ N = 10; Title = 'Host stop'; Proves = 'the Host shuts down by itself on Ctrl+C'; Body = { Test-HostStop } }
    )
    foreach ($s in $steps) {
        if ($s.N -le $Until) { Invoke-Step $s.N $s.Title $s.Proves $s.Body }
    }
    if ($Until -lt 10) { Write-Host ''; Write-Host "stopped after step $Until as asked" }
}
catch { Write-Host "STOPPED: $($_.Exception.Message)" }
finally {
    Stop-Everything
    Write-Host ''
    Write-Host '[11] Summary'
    foreach ($r in $script:Results) { Write-Host ('    step {0,2} {1}: {2}' -f $r.N, $r.Title, $(if ($r.Ok) { 'OK' } else { 'FAILED' })) }
    if ($script:LogDir) { Write-Host "    log folder: $script:LogDir" }
    if ($script:Results.Count -eq $Until -and @($script:Results | Where-Object { -not $_.Ok }).Count -eq 0) { $exitCode = 0 }
}
exit $exitCode
