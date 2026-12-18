param([switch] $Verbose)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$contract = Get-Content -LiteralPath (Join-Path $root 'contracts/ipc-2.0.json') -Raw | ConvertFrom-Json
$failures = [Collections.Generic.List[string]]::new()
try { & (Join-Path $PSScriptRoot 'gen-ipc-v2-contract.ps1') -Check }
catch { $failures.Add($_.Exception.Message) }
$hostText = Get-Content -LiteralPath (Join-Path $root 'src/NetDM.Host/Transport/HostV2Connection.cs') -Raw
$dmText = Get-Content -LiteralPath (Join-Path $root 'dm/netdm_bridge.dm') -Raw
foreach ($op in @($contract.operations | Where-Object direction -eq 'dm2host')) {
    if ($hostText -notmatch [regex]::Escape("`"$($op.name)`"")) {
        $failures.Add("v2 operation '$($op.name)' has no Host handler.")
    }
}
foreach ($event in @($contract.events)) {
    if ($hostText -notmatch [regex]::Escape("`"$($event.name)`"")) {
        $failures.Add("v2 event '$($event.name)' is not emitted by the Host.")
    }
}
foreach ($capability in @($contract.capabilities)) {
    if ($hostText -notmatch 'IpcV2Contract\.Capabilities') {
        $failures.Add("v2 capabilities are not advertised from the generated contract.")
    }
}
if ($hostText -notmatch 'IpcV2Contract\.ProtocolMajor' -or $hostText -notmatch 'IpcV2Contract\.ProtocolMinor') {
    $failures.Add('HostV2Connection must take protocol constants from the generated v2 contract.')
}
if ($dmText -notmatch 'NETDM_IPC2_PROTOCOL_MAJOR' -or $dmText -notmatch 'NETDM_IPC2_PROTOCOL_MINOR') {
    $failures.Add('DM v2 bridge must use the generated protocol version defines.')
}
if ($hostText -notmatch 'MaxBatch' -or $hostText -notmatch 'MaxFrameBytes') {
    $failures.Add('Host v2 limits must come from the contract constants.')
}
$pipeText = Get-Content -LiteralPath (Join-Path $root 'src/NetDM.Host/Transport/PipeHostedService.cs') -Raw
if ($pipeText -notmatch 'IpcV2Contract\.MaxConnections' -or
    $pipeText -notmatch 'IpcV2Contract\.PipeBufferBytes') {
    $failures.Add('Host IPC listener limits must come from the generated v2 contract.')
}
if ($pipeText -match 'NETDM_IPC_MODE|IpcContract|NetDM\.Services|GameNetworkService|\bNetworkRuntime\b') {
    $failures.Add('Host IPC listener still references legacy IPC 1.2 or game runtime paths.')
}
if ($Verbose) {
    foreach ($op in @($contract.operations)) { Write-Host "  $($op.plane): $($op.name)" }
}
if ($failures.Count) {
    Write-Host 'IPC_V2_CONTRACT_FAILED'
    $failures | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host ("IPC_V2_CONTRACT_PASS operations={0} events={1} capabilities={2}" -f
    @($contract.operations).Count, @($contract.events).Count, @($contract.capabilities).Count)
