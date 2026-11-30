param(
    [Parameter(Mandatory)] [string] $BuildDirectory,
    [Parameter(Mandatory)] [string] $BridgeDll,
    [Parameter(Mandatory)] [string] $TestList,
    [string] $HostDll = 'src/NetDM.Host/bin/Release/net10.0/NetDM.Host.dll',
    [string] $DreamDaemon = (Join-Path ${env:ProgramFiles(x86)} 'BYOND/bin/dd.exe'),
    [string] $LogDirectory = 'netdm-p3',
    [int] $TimeoutMinutes = 20,
    # Map config JSON for UNIT_TESTS builds without LOWMEMORYMODE, relative to the build directory.
    [string] $Map,
    [switch] $NoObserve,
    [switch] $NetworkCameras,
    [switch] $CaptureHostDump,
    # NET-026: sample DreamDaemon/Host working set, private bytes and handles during the run.
    [switch] $MeasureProcess,
    # NET-019: sample the Host's NETRUN tick/route/IPC latency windows during the run.
    [switch] $NetrunMetrics,
    [switch] $SchedulerProfile
)
# Runs focused BlueMoon unit tests in a real DreamDaemon with a live netDM Host on a private pipe.
$ErrorActionPreference = 'Stop'
$build = (Resolve-Path -LiteralPath $BuildDirectory).Path
$hostPath = (Resolve-Path -LiteralPath $HostDll).Path
$list = (Resolve-Path -LiteralPath $TestList).Path
$profileSelected = @(Get-Content -LiteralPath $list | ForEach-Object { $_.Trim() }) -ccontains '/datum/unit_test/netdm_background_service'
if ($profileSelected -and -not $SchedulerProfile) {
    throw 'netdm_background_service requires -SchedulerProfile.'
}
Copy-Item -LiteralPath $BridgeDll -Destination (Join-Path $build 'netdm_byond.dll') -Force
$pipe = 'netdm-unit-' + [guid]::NewGuid().ToString('N')
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start(); $port = $probe.LocalEndpoint.Port; $probe.Stop()

function Start-Logged([string] $File, [string[]] $Arguments, [hashtable] $Environment, [string] $Directory, [string] $Log) {
    $info = [Diagnostics.ProcessStartInfo]::new($File)
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $info.WorkingDirectory = $Directory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($key in $Environment.Keys) { $info.Environment[$key] = $Environment[$key] }
    $process = [Diagnostics.Process]::Start($info)
    return @{ Process = $process; Out = $process.StandardOutput.ReadToEndAsync(); Err = $process.StandardError.ReadToEndAsync(); Log = $Log }
}

function Save-HostDump([Diagnostics.Process] $Process, [string] $Directory) {
    if (-not $CaptureHostDump -or $Process.HasExited) { return }
    $tool = Get-Command dotnet-dump -CommandType Application -ErrorAction SilentlyContinue
    if (-not $tool) { Write-Host 'Host dump unavailable (dotnet-dump missing).'; return }
    $capture = $null
    try {
        $null = [IO.Directory]::CreateDirectory($Directory)
        $dump = Join-Path $Directory 'netdm-host.dmp'
        $capture = Start-Logged $tool.Source @('collect', '-p', "$($Process.Id)", '--type', 'Triage', '-o', $dump) @{} $Directory 'dotnet-dump.log'
        if (-not $capture.Process.WaitForExit(15000)) {
            $capture.Process.Kill($true)
            $capture.Process.WaitForExit()
            Write-Host 'Host dump timed out.'
        }
        $capture.Out.GetAwaiter().GetResult() + $capture.Err.GetAwaiter().GetResult() |
            Set-Content -LiteralPath (Join-Path $Directory $capture.Log)
        if ($capture.Process.ExitCode -eq 0 -and (Test-Path -LiteralPath $dump)) {
            Write-Host "Host dump: $dump"
        }
        else { Write-Host "Host dump collection failed (exit $($capture.Process.ExitCode))." }
    }
    catch { Write-Host "Host dump collection failed: $_" }
    finally { if ($null -ne $capture) { $capture.Process.Dispose() } }
}

$common = @{ NETDM_IPC_MODE = 'v1'; NETDM_PIPE_NAME = $pipe }
$LogDirectory = "$LogDirectory-" + (Get-Date -Format 'HHmmss')
$logRoot = Join-Path $build "data/logs/$LogDirectory"
# The research ledger journal of this run's round lies next to its logs.
$hostEnv = $common + @{ NetDM__HttpPort = "$port"; Logging__LogLevel__Default = 'Warning'; Logging__LogLevel__NetDM = 'Information'
    NetDM__ResearchDirectory = (Join-Path $logRoot 'research'); NetDM__NetLife = '1'
    NetDM__SchedulerProfile = if ($SchedulerProfile) { 'true' } else { 'false' } }
$host_ = $null
$game = $null
$environmentFailure = $null
$testFailure = $false
$baseUrl = "http://127.0.0.1:$port"
try {
    $host_ = Start-Logged (Get-Command dotnet).Source @($hostPath) $hostEnv (Split-Path $hostPath) 'host.log'
    $ready = $false
    for ($i = 0; $i -lt 100 -and -not $ready; $i++) {
        if ($host_.Process.HasExited) { throw "Host exited during IPC startup with code $($host_.Process.ExitCode)." }
        try { $ready = (Invoke-WebRequest "$baseUrl/api/readiness/ipc" -SkipHttpErrorCheck -TimeoutSec 2).StatusCode -eq 200 }
        catch { Start-Sleep -Milliseconds 200 }
    }
    if (-not $ready) { throw 'Host IPC did not become ready.' }
    if ($SchedulerProfile) {
        # Method discovery checks that the profile was compiled in without issuing its one load burst.
        $profileEndpoint = Invoke-WebRequest "$baseUrl/api/diagnostics/scheduler/background" -SkipHttpErrorCheck -TimeoutSec 2
        if ($profileEndpoint.StatusCode -ne 405) {
            throw '-SchedulerProfile requires a Host built with -p:NetDMSchedulerProfile=true.'
        }
    }
    $gameEnv = $common + @{ NETDM_SERVER_ID = 'unit-p3'; NETDM_TEST_HTTP = $baseUrl
        NETDM_TEST_SCHEDULER_PROFILE = if ($SchedulerProfile) { '1' } else { '0' } }
    if (-not $NoObserve) { $gameEnv.NETDM_OBSERVE = '1' }
    if ($NetworkCameras) { $gameEnv.NETDM_CAMERA_MODE = 'authoritative' }
# The dive layer is opt-in per round: the automated test round enables it explicitly.
$gameEnv.NETDM_NET_IMMERSION = '1'
    $params = "log-directory=$LogDirectory&unit-test-list=$list"
    if ($Map) { $params += "&unit-test-map=$Map" }
    $started = Get-Date
    $game = Start-Logged $DreamDaemon @('tgstation.m.dmb', '-close', '-trusted', '-verbose', '-params', $params) $gameEnv $build 'dd.log'
    $trace = Join-Path $build 'netdm-unit-trace.log'
    Set-Content -LiteralPath $trace -Value ''
    $metrics = if ($MeasureProcess) { Join-Path $logRoot 'process-metrics.csv' } else { $null }
    # NET-019: append one JSON line per probe so the live tick/IPC percentiles survive the run.
    $netrunTrace = if ($NetrunMetrics) { Join-Path $logRoot 'netrun-metrics.jsonl' } else { $null }
    if ($netrunTrace) {
        $null = New-Item -ItemType Directory -Force -Path $logRoot
        Set-Content -LiteralPath $netrunTrace -Value ''
    }
    if ($metrics) {
        $null = New-Item -ItemType Directory -Force -Path $logRoot
        Set-Content -LiteralPath $metrics -Value 'utc,role,pid,workingSet,privateBytes,pagedBytes,handleCount,threadCount'
    }
    function Add-Metric([string] $Role, [Diagnostics.Process] $Process) {
        if (-not $metrics -or $Process.HasExited) { return }
        try {
            $Process.Refresh()
            Add-Content -LiteralPath $metrics -Value ("{0},{1},{2},{3},{4},{5},{6},{7}" -f
                ([DateTime]::UtcNow.ToString('o')), $Role, $Process.Id, $Process.WorkingSet64,
                $Process.PrivateMemorySize64, $Process.PagedMemorySize64, $Process.HandleCount, $Process.Threads.Count)
        } catch { }
    }
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    $healthFailures = 0
    while (-not $game.Process.WaitForExit(2000)) {
        Add-Metric 'game' $game.Process
        Add-Metric 'host' $host_.Process
        if ($host_.Process.HasExited) {
            Write-Host ("Host exited during the run with code {0}; stopping DreamDaemon." -f $host_.Process.ExitCode)
            $environmentFailure = "host_exit_$($host_.Process.ExitCode)"
            break
        }
        if ((Get-Date) -gt $deadline) {
            Write-Host 'DreamDaemon timed out.'
            $environmentFailure = 'dreamdaemon_timeout'
            break
        }
        try {
            $health = Invoke-RestMethod "$baseUrl/api/health" -TimeoutSec 2
            if ($health.status -ne 'ok' -or $health.processId -ne $host_.Process.Id) {
                throw 'Unexpected health response for the test Host.'
            }
            $healthFailures = 0
        }
        catch {
            $healthFailures++
            Add-Content -LiteralPath $trace -Value ("{0:HH:mm:ss} health failed ({1}): {2}" -f (Get-Date), $healthFailures, $_.Exception.Message)
            if ($healthFailures -ge 15) {
                Write-Host "Host stopped responding to health probes ($healthFailures consecutive failures)."
                $environmentFailure = 'host_unresponsive'
                break
            }
            continue
        }
        # A responsive Host can return 503 during bootstrap or a network resync.
        try {
            $ready = Invoke-WebRequest "$baseUrl/api/readiness/network" -SkipHttpErrorCheck -TimeoutSec 2
            Add-Content -LiteralPath $trace -Value ("{0:HH:mm:ss} health=200 network={1} {2}" -f (Get-Date), $ready.StatusCode, $ready.Content)
        }
        catch {
            Add-Content -LiteralPath $trace -Value ("{0:HH:mm:ss} health=200 network probe failed: {1}" -f (Get-Date), $_.Exception.Message)
        }
        try {
            $summary = Invoke-RestMethod "$baseUrl/api/game/summary" -TimeoutSec 2
            Add-Content -LiteralPath $trace -Value ("{0:HH:mm:ss} summary nodes={1} links={2} radios={3}" -f (Get-Date),
                $summary.nodes, $summary.links, $summary.radios)
        }
        catch {
            Add-Content -LiteralPath $trace -Value ("{0:HH:mm:ss} summary probe failed: {1}" -f (Get-Date), $_.Exception.Message)
        }
        if ($netrunTrace) {
            try {
                $netrunSample = Invoke-RestMethod "$baseUrl/api/game/netrun-metrics" -TimeoutSec 2
                # Collect periodic tick, transport and scheduler samples in the same trace.
                $gameSample = try { Invoke-RestMethod "$baseUrl/api/game/status" -TimeoutSec 2 } catch { $null }
                # Proving that a worker was parked at enqueue requires a sample at that event.
                $schedulerSample = try { Invoke-RestMethod "$baseUrl/api/scheduler" -TimeoutSec 2 } catch { $null }
                $record = ConvertTo-Json @{ at = (Get-Date).ToString('o'); netrun = $netrunSample; game = $gameSample; scheduler = $schedulerSample } -Compress -Depth 8
                Add-Content -LiteralPath $netrunTrace -Value $record
            }
            catch {
                Add-Content -LiteralPath $trace -Value ("{0:HH:mm:ss} netrun metrics probe failed: {1}" -f (Get-Date), $_.Exception.Message)
            }
        }
    }
    if ($environmentFailure) {
        Write-Host "NETDM_LIVE_ENVIRONMENT_FAILURE $environmentFailure"
        Save-HostDump $host_.Process $logRoot
        if (-not $game.Process.HasExited) { $game.Process.Kill($true) }
        $game.Process.WaitForExit()
    }
    elseif ($game.Process.ExitCode -ne 0) {
        $environmentFailure = "dreamdaemon_exit_$($game.Process.ExitCode)"
        Write-Host "NETDM_LIVE_ENVIRONMENT_FAILURE $environmentFailure"
    }
    Write-Host ("DreamDaemon finished in {0:N0} s, exit {1}" -f ((Get-Date) - $started).TotalSeconds, $game.Process.ExitCode)
    if ($metrics -and (Test-Path -LiteralPath $metrics)) {
        # Process counters cannot be read after exit: peaks come from the samples taken during the run.
        $rows = Import-Csv -LiteralPath $metrics
        $gameRows = @($rows | Where-Object role -eq 'game')
        $hostRows = @($rows | Where-Object role -eq 'host')
        $gameWs = if ($gameRows.Count) { [long]($gameRows | Measure-Object workingSet -Maximum).Maximum } else { 0 }
        $gamePriv = if ($gameRows.Count) { [long]($gameRows | Measure-Object privateBytes -Maximum).Maximum } else { 0 }
        $hostWs = if ($hostRows.Count) { [long]($hostRows | Measure-Object workingSet -Maximum).Maximum } else { 0 }
        $hostPriv = if ($hostRows.Count) { [long]($hostRows | Measure-Object privateBytes -Maximum).Maximum } else { 0 }
        Write-Host ("PROCESS_METRICS metrics={0} samplesGame={1} samplesHost={2} peakGameWorkingSet={3} peakGamePrivate={4} peakHostWorkingSet={5} peakHostPrivate={6}" -f
            $metrics, $gameRows.Count, $hostRows.Count, $gameWs, $gamePriv, $hostWs, $hostPriv)
    }
    $ddOut = $game.Out.GetAwaiter().GetResult() + $game.Err.GetAwaiter().GetResult()
    Set-Content -LiteralPath (Join-Path $build 'netdm-unit-dd.log') -Value $ddOut
    $ddOut -split "`n" | Where-Object {
        $_ -match '^(netDM\b|(PASS|FAIL):?\s|::.*?/datum/unit_test/|\s+REASON #)'
    } | Select-Object -Last 60
    $results = Join-Path $logRoot 'unit_tests.json'
    if (Test-Path -LiteralPath $results) {
        $json = Get-Content -LiteralPath $results -Raw | ConvertFrom-Json -AsHashtable
        foreach ($name in $json.Keys) {
            $entry = $json[$name]
            Write-Host ("RESULT {0} status={1} wall={2} {3}" -f $name, $entry.status, $entry.wall, $entry.message)
            if ($entry.status -ne 0) { $testFailure = $true }
        }
    }
    else {
        $environmentFailure = 'results_missing'
        Write-Host 'unit_tests.json is missing.'
        Write-Host 'NETDM_LIVE_ENVIRONMENT_FAILURE results_missing'
    }
    $cleanRun = Test-Path -LiteralPath (Join-Path $logRoot 'clean_run.lk') -PathType Leaf
    Write-Host ("clean_run.lk: {0}" -f $cleanRun)
    if (-not $cleanRun -and -not $testFailure -and -not $environmentFailure) {
        $environmentFailure = 'clean_run_missing'
        Write-Host 'NETDM_LIVE_ENVIRONMENT_FAILURE clean_run_missing'
    }
    if ($profileSelected -and -not $testFailure -and -not $environmentFailure) {
        $repeatTrigger = Invoke-WebRequest -Method Post "$baseUrl/api/diagnostics/scheduler/background" -SkipHttpErrorCheck -TimeoutSec 2
        if ($repeatTrigger.StatusCode -eq 409) {
            Write-Host 'SCHEDULER_PROFILE_SINGLE_BURST_PASS'
        }
        else {
            $testFailure = $true
            Write-Host ("RESULT /datum/unit_test/netdm_background_service status=1 repeat_trigger_status={0}" -f $repeatTrigger.StatusCode)
        }
    }
    if (-not $environmentFailure) {
        $summary = Invoke-RestMethod "$baseUrl/api/game/summary" -TimeoutSec 5 -ErrorAction SilentlyContinue
        if ($summary) { Write-Host ("Host summary after run: " + ($summary | ConvertTo-Json -Compress -Depth 4)) }
    }
}
finally {
    if ($null -ne $game) {
        if (-not $game.Process.HasExited) { $game.Process.Kill($true); $game.Process.WaitForExit() }
        $game.Process.Dispose()
    }
    if ($null -ne $host_) {
        if (-not $host_.Process.HasExited) { $host_.Process.Kill($true); $host_.Process.WaitForExit() }
        $hostOut = $host_.Out.GetAwaiter().GetResult() + $host_.Err.GetAwaiter().GetResult()
        Set-Content -LiteralPath (Join-Path $build 'netdm-unit-host.log') -Value $hostOut
        $host_.Process.Dispose()
    }
    Write-Host "Logs: $logRoot"
}
if ($environmentFailure) { exit 2 }
if ($testFailure) { exit 1 }
