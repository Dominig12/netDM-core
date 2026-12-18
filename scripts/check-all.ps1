param(
    # host: Host build, neutral core smoke tests, IPC v2 and architecture guards.
    # bridge: Win32 BYOND bridge build, native ABI/IPC integration and a real DreamDaemon world.
    [string[]] $Only = @('host'),
    [string] $BridgeDll = 'TestResults\p3-bridge\netdm_byond.dll'
)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$groups = @($Only | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$known = @('host', 'bridge', 'all')
$unknown = @($groups | Where-Object { $_ -notin $known })
if ($unknown.Count) { throw "Unknown group: $($unknown -join ', '). Use $($known -join ', ')." }
if ($groups -contains 'all') { $groups = @('host', 'bridge') }

$results = [Collections.Generic.List[object]]::new()
$logs = (New-Item -ItemType Directory -Force -Path (Join-Path 'TestResults' ("check-all-{0:yyyyMMdd-HHmmss}" -f (Get-Date)))).FullName
$hostOutput = Join-Path $logs 'host'
$hostDll = Join-Path $hostOutput 'NetDM.Host.dll'

function Invoke-Check([string] $Name, [scriptblock] $Body, [scriptblock] $Passed = { $LASTEXITCODE -eq 0 }) {
    Write-Host "== $Name"
    $log = Join-Path $logs (($Name -replace '[^A-Za-z0-9]+', '-').Trim('-') + '.log')
    $started = Get-Date
    $ok = $false
    $output = @()
    try {
        $global:LASTEXITCODE = 0
        $output = @(& $Body 2>&1 | ForEach-Object { "$_" })
        Set-Content -LiteralPath $log -Value $output
        $ok = [bool](& $Passed $output)
    }
    catch {
        $output = @("$_")
        try { Add-Content -LiteralPath $log -Value "$_" } catch { }
    }
    if (-not $ok) { $output | Select-Object -Last 25 | ForEach-Object { Write-Host "   $_" } }
    $seconds = [int]((Get-Date) - $started).TotalSeconds
    Write-Host ("   {0} in {1} s, log {2}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $seconds, $log)
    $results.Add([pscustomobject]@{ Check = $Name; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Seconds = $seconds })
}

if ($groups -contains 'host' -or $groups -contains 'bridge') {
    Invoke-Check 'Host build' { dotnet build src/NetDM.Host -c Release -nologo -v quiet -o $hostOutput }
}
$hostBuilt = ($results | Where-Object Check -eq 'Host build').Result -eq 'PASS'

if ($groups -contains 'host') {
    Invoke-Check 'Core smoke tests' { dotnet run --project tests/NetDM.SmokeTests -c Release }
    Invoke-Check 'Benchmark host build' { dotnet build src/NetDM.BenchmarkHost -c Release -nologo -v quiet }
    if ($hostBuilt) {
        Invoke-Check 'Host IPC v2' { pwsh -NoProfile -File tests/host-ipc.ps1 -HostDll $hostDll } `
            { param($out) $LASTEXITCODE -eq 0 -and ($out -match 'NETDM_HOST_V2_IPC_PASS') }
    }
    Invoke-Check 'IPC v2 contract generation' {
        pwsh -NoProfile -File scripts/gen-ipc-v2-contract.ps1 -Check
    } { param($out) $out -match 'IPC_V2_CONTRACT_GEN_OK' }
    Invoke-Check 'IPC v2 contract truth' {
        pwsh -NoProfile -File scripts/check-ipc-v2-contract.ps1
    } { param($out) $out -match 'IPC_V2_CONTRACT_PASS' }
    Invoke-Check 'Architecture guardrails' {
        pwsh -NoProfile -File scripts/check-architecture.ps1
    } { param($out) $out -match 'ARCHITECTURE_GUARD_PASS' }
}

if ($groups -contains 'bridge') {
    Invoke-Check 'BYOND bridge build' {
        pwsh -NoProfile -File native/byond/build.ps1 -Destination (Split-Path $BridgeDll)
    } { param($out) $LASTEXITCODE -eq 0 -and ($out -match 'NETDM_BRIDGE_READY') }
    if ($results[-1].Result -eq 'PASS' -and $hostBuilt) {
        Invoke-Check 'BYOND native ABI and IPC v2' {
            pwsh -NoProfile -File scripts/test-byond-bridge.ps1 -BridgeBuild (Split-Path $BridgeDll) -HostDll $hostDll
        } {
            param($out)
            $LASTEXITCODE -eq 0 -and ($out -match 'NETDM_LIMITS_PASS') -and
                ($out -match 'NETDM_QUEUES_PASS') -and ($out -match 'framed IPC v2')
        }
        if ($results[-1].Result -eq 'PASS') {
            Invoke-Check 'BYOND DreamDaemon IPC v2' {
                pwsh -NoProfile -File scripts/test-byond-v2.ps1 -BridgeDll $BridgeDll -HostDll $hostDll
            } { param($out) $LASTEXITCODE -eq 0 -and ($out -match 'NETDM_V2_DM_PASS') }
        }
    }
}

Write-Host ''
$results | Format-Table -AutoSize | Out-String | Write-Host
Write-Host "Logs: $logs"
if ($results | Where-Object Result -eq 'FAIL') { exit 1 }
